using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PicHarbor.Core.Link;

/// <summary>Describes the LiveLink service advertised over mDNS/Bonjour.</summary>
public sealed record MdnsServiceInfo(
    string InstanceName,
    string ServiceType,
    string Domain,
    int Port,
    string HostName,
    IReadOnlyList<IPAddress> Addresses,
    IReadOnlyDictionary<string, string> TxtRecords)
{
    /// <summary>Creates a service advertisement descriptor for a listening <see cref="LinkHost"/>.</summary>
    public static MdnsServiceInfo ForLinkHost(
        string computerName,
        int port,
        string fingerprint,
        IReadOnlyList<IPAddress> addresses)
    {
        string normalizedFingerprint = fingerprint.Trim().ToLowerInvariant();
        string instanceLabel = MdnsBroadcaster.SanitizeInstanceLabel(computerName, normalizedFingerprint);
        string hostLabel = MdnsBroadcaster.BuildHostLabel(normalizedFingerprint);
        string displayName = string.IsNullOrWhiteSpace(computerName) ? Environment.MachineName : computerName.Trim();
        var txt = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LinkProtocol.MdnsTxtKeyFingerprint] = normalizedFingerprint,
            [LinkProtocol.MdnsTxtKeyName] = displayName,
            [LinkProtocol.MdnsTxtKeyVersion] = LinkProtocol.Version.ToString(CultureInfo.InvariantCulture),
        };
        return new MdnsServiceInfo(
            InstanceName: instanceLabel,
            ServiceType: LinkProtocol.MdnsServiceType,
            Domain: LinkProtocol.MdnsDomain,
            Port: port,
            HostName: hostLabel,
            Addresses: addresses,
            TxtRecords: txt);
    }
}

internal interface IMdnsTransport : IAsyncDisposable
{
    IReadOnlyList<IPAddress> LocalAddresses { get; }

    Task SendMulticastAsync(byte[] payload, CancellationToken cancellationToken);

    Task SendUnicastAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken);

    Task<(byte[] Payload, IPEndPoint RemoteEndPoint)?> ReceiveAsync(CancellationToken cancellationToken);
}

internal sealed class UdpMdnsTransport : IMdnsTransport
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse(LinkProtocol.MdnsMulticastAddress);
    private static readonly IPEndPoint MulticastEndPoint = new(MulticastAddress, LinkProtocol.MdnsPort);

    private readonly Socket receiveSocket;
    private readonly List<Socket> sendSockets;
    private readonly IReadOnlyList<IPAddress> localAddresses;
    private int disposed;

    private UdpMdnsTransport(Socket receiveSocket, List<Socket> sendSockets, IReadOnlyList<IPAddress> localAddresses)
    {
        this.receiveSocket = receiveSocket;
        this.sendSockets = sendSockets;
        this.localAddresses = localAddresses;
    }

    public IReadOnlyList<IPAddress> LocalAddresses => localAddresses;

    public static UdpMdnsTransport? TryOpen(Action<string>? log = null)
    {
        IReadOnlyList<IPAddress> lanAddresses = MdnsBroadcaster.DiscoverLanIpv4Addresses();
        if (lanAddresses.Count == 0)
        {
            log?.Invoke("mDNS broadcast skipped: no operational LAN IPv4 interfaces found.");
            return null;
        }

        Socket? rx = null;
        var txSockets = new List<Socket>();
        try
        {
            rx = CreateMdnsSocket();
            rx.Bind(new IPEndPoint(IPAddress.Any, LinkProtocol.MdnsPort));
            rx.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);

            var joinedAddresses = new List<IPAddress>();
            foreach (IPAddress lanIp in lanAddresses)
            {
                try
                {
                    rx.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.AddMembership,
                        new MulticastOption(MulticastAddress, lanIp));
                    joinedAddresses.Add(lanIp);
                }
                catch (SocketException ex)
                {
                    log?.Invoke($"mDNS multicast join failed on {lanIp}: {ex.Message}");
                }
            }

            if (joinedAddresses.Count == 0)
            {
                rx.Dispose();
                return null;
            }

            foreach (IPAddress lanIp in joinedAddresses)
            {
                Socket? tx = null;
                try
                {
                    tx = CreateMdnsSocket();
                    tx.Bind(new IPEndPoint(lanIp, LinkProtocol.MdnsPort));
                    tx.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                    txSockets.Add(tx);
                }
                catch (SocketException ex)
                {
                    tx?.Dispose();
                    log?.Invoke($"mDNS interface send bind failed on {lanIp}: {ex.Message}");
                }
            }

            return new UdpMdnsTransport(rx, txSockets, joinedAddresses);
        }
        catch (Exception ex) when (ex is SocketException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            foreach (Socket s in txSockets)
            {
                s.Dispose();
            }

            rx?.Dispose();
            log?.Invoke($"mDNS transport open failed: {ex.Message}");
            return null;
        }
    }

    public async Task SendMulticastAsync(byte[] payload, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        if (sendSockets.Count == 0)
        {
            await receiveSocket.SendToAsync(payload, SocketFlags.None, MulticastEndPoint, cancellationToken).ConfigureAwait(false);
            return;
        }

        foreach (Socket socket in sendSockets)
        {
            try
            {
                await socket.SendToAsync(payload, SocketFlags.None, MulticastEndPoint, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // Keep sending on remaining LAN interfaces.
            }
        }
    }

    public async Task SendUnicastAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        await receiveSocket.SendToAsync(payload, SocketFlags.None, target, cancellationToken).ConfigureAwait(false);
    }

    public async Task<(byte[] Payload, IPEndPoint RemoteEndPoint)?> ReceiveAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return null;
        }

        byte[] buffer = new byte[4096];
        EndPoint anyRemote = new IPEndPoint(IPAddress.Any, 0);
        SocketReceiveFromResult result = await receiveSocket
            .ReceiveFromAsync(buffer, SocketFlags.None, anyRemote, cancellationToken)
            .ConfigureAwait(false);

        if (result.ReceivedBytes <= 0 || result.RemoteEndPoint is not IPEndPoint remote)
        {
            return null;
        }

        byte[] exact = new byte[result.ReceivedBytes];
        Buffer.BlockCopy(buffer, 0, exact, 0, result.ReceivedBytes);
        return (exact, remote);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        foreach (Socket s in sendSockets)
        {
            try { s.Dispose(); } catch (ObjectDisposedException) { }
        }

        try { receiveSocket.Dispose(); } catch (ObjectDisposedException) { }
        return ValueTask.CompletedTask;
    }

    private static Socket CreateMdnsSocket()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (OperatingSystem.IsWindows())
        {
            socket.ExclusiveAddressUse = false;
        }

        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        return socket;
    }
}

/// <summary>
/// Minimal cross-platform mDNS/DNS-SD responder (RFC 6762 / RFC 6763) that advertises
/// <c>_picharbor._tcp.local</c> on LAN interfaces and revokes the service on disposal.
/// </summary>
public sealed class MdnsBroadcaster : IAsyncDisposable
{
    /// <summary>Default TTL in seconds for active mDNS records.</summary>
    public const uint DefaultTtlSeconds = 120;

    /// <summary>TTL used for RFC 6762 §10.1 goodbye packets when revoking a service.</summary>
    public const uint GoodbyeTtlSeconds = 0;

    private static readonly string[] MetaServiceLabels = ["_services", "_dns-sd", "_udp", LinkProtocol.MdnsDomain];

    private readonly IMdnsTransport transport;
    private readonly MdnsServiceInfo service;
    private readonly Action<string> log;
    private readonly TimeSpan repeatAnnouncementDelay;
    private readonly CancellationTokenSource lifetime = new();

    private readonly string[] serviceTypeLabels;
    private readonly string[] instanceLabels;
    private readonly string[] hostLabels;
    private readonly byte[] txtRData;
    private readonly byte[] srvRData;
    private readonly byte[] ptrToInstanceRData;
    private readonly byte[] ptrToServiceTypeRData;

    private Task? backgroundTask;
    private int disposed;

    internal MdnsBroadcaster(
        IMdnsTransport transport,
        MdnsServiceInfo service,
        Action<string>? log = null,
        TimeSpan? repeatAnnouncementDelay = null)
    {
        this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.log = log ?? DefaultLog;
        this.repeatAnnouncementDelay = repeatAnnouncementDelay ?? TimeSpan.FromSeconds(1);

        string[] serviceParts = service.ServiceType.Split('.', StringSplitOptions.RemoveEmptyEntries);
        serviceTypeLabels = [.. serviceParts, service.Domain];
        instanceLabels = [service.InstanceName, .. serviceTypeLabels];
        hostLabels = [service.HostName, service.Domain];

        txtRData = MdnsTxtRecord.Encode(service.TxtRecords);
        srvRData = MdnsPacket.EncodeSrvRData(0, 0, checked((ushort)service.Port), hostLabels);
        ptrToInstanceRData = MdnsPacket.EncodeLabels(instanceLabels);
        ptrToServiceTypeRData = MdnsPacket.EncodeLabels(serviceTypeLabels);
    }

    /// <summary>True while the service is registered and actively responding to mDNS queries.</summary>
    public bool IsActive => Volatile.Read(ref disposed) == 0 && backgroundTask is not null;

    /// <summary>Service metadata currently advertised.</summary>
    public MdnsServiceInfo Service => service;

    /// <summary>
    /// Attempts to start a broadcaster for a listening <see cref="LinkHost"/>.
    /// Returns <see langword="null"/> if mDNS cannot be started (errors are logged and never thrown).
    /// </summary>
    internal static MdnsBroadcaster? TryStartForLinkHost(
        string computerName,
        int port,
        string fingerprint,
        Func<IMdnsTransport>? transportFactory = null,
        Action<string>? log = null,
        TimeSpan? repeatAnnouncementDelay = null)
    {
        Action<string> logger = log ?? DefaultLog;
        IMdnsTransport? transport = null;
        try
        {
            transport = transportFactory is not null
                ? transportFactory()
                : UdpMdnsTransport.TryOpen(logger);

            if (transport is null)
            {
                return null;
            }

            IReadOnlyList<IPAddress> addresses = transport.LocalAddresses;
            if (addresses.Count == 0)
            {
                _ = transport.DisposeAsync();
                logger("mDNS broadcast skipped: transport reported no LAN addresses.");
                return null;
            }

            MdnsServiceInfo info = MdnsServiceInfo.ForLinkHost(computerName, port, fingerprint, addresses);
            var broadcaster = new MdnsBroadcaster(transport, info, logger, repeatAnnouncementDelay);
            broadcaster.Start();
            return broadcaster;
        }
        catch (Exception ex)
        {
            if (transport is not null)
            {
                try { _ = transport.DisposeAsync(); } catch (Exception) { }
            }

            logger($"mDNS broadcast failed to start: {ex.Message}");
            return null;
        }
    }

    /// <summary>Starts the announcement and query-responder background loop.</summary>
    public void Start()
    {
        if (Volatile.Read(ref disposed) != 0 || backgroundTask is not null)
        {
            return;
        }

        backgroundTask = Task.Run(RunAsync, CancellationToken.None);
    }

    /// <summary>Stops responding, broadcasts an RFC 6762 goodbye packet (TTL=0), and closes the transport.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        bool wasStarted = backgroundTask is not null;
        if (backgroundTask is not null)
        {
            try
            {
                await backgroundTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best-effort wait; proceed with goodbye and socket teardown.
            }
        }

        if (wasStarted)
        {
            try
            {
                byte[] goodbye = BuildAnnouncementPacket(GoodbyeTtlSeconds);
                using var goodbyeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                await transport.SendMulticastAsync(goodbye, goodbyeCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log($"mDNS goodbye broadcast failed: {ex.Message}");
            }
        }

        try
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log($"mDNS transport dispose failed: {ex.Message}");
        }

        lifetime.Dispose();
    }

    /// <summary>Returns true when <paramref name="address"/> is an RFC 1918 private LAN IPv4 address.</summary>
    public static bool IsPrivateLanIpv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }

        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>Enumerates operational, multicast-capable, non-loopback, non-tunnel LAN IPv4 addresses.</summary>
    public static IReadOnlyList<IPAddress> DiscoverLanIpv4Addresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || !nic.SupportsMulticast
                    || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation unicast in props.UnicastAddresses)
                {
                    if (IsPrivateLanIpv4(unicast.Address) && !result.Contains(unicast.Address))
                    {
                        result.Add(unicast.Address);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return result;
    }

    internal static string SanitizeInstanceLabel(string? computerName, string fallbackFingerprint)
    {
        string raw = string.IsNullOrWhiteSpace(computerName) ? Environment.MachineName : computerName.Trim();
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (!char.IsControl(ch))
            {
                sb.Append(ch);
            }
        }

        string cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0)
        {
            string suffix = fallbackFingerprint.Length >= 8 ? fallbackFingerprint[..8] : "host";
            cleaned = $"PicHarbor-{suffix}";
        }

        return MdnsTxtRecord.TruncateUtf8(cleaned, 63);
    }

    internal static string BuildHostLabel(string fingerprint)
    {
        var sb = new StringBuilder("picharbor-");
        int taken = 0;
        foreach (char ch in fingerprint)
        {
            if (char.IsAsciiHexDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                if (++taken == 8)
                {
                    break;
                }
            }
        }

        if (taken == 0)
        {
            sb.Append("host");
        }

        return sb.ToString();
    }

    internal byte[] BuildAnnouncementPacket(uint ttl)
    {
        var answers = new List<MdnsResourceRecord>(3 + service.Addresses.Count)
        {
            CreatePtrRecord(ttl),
            CreateSrvRecord(ttl),
            CreateTxtRecord(ttl),
        };
        foreach (IPAddress ip in service.Addresses)
        {
            answers.Add(CreateARecord(ip, ttl));
        }

        return MdnsPacket.BuildResponse(0, answers);
    }

    internal (byte[] Packet, bool Unicast)? BuildQueryResponse(MdnsQuery query, IPEndPoint remoteEndPoint)
    {
        var answers = new List<MdnsResourceRecord>();
        var additionals = new List<MdnsResourceRecord>();
        bool anyUnicast = false;
        bool legacyUnicast = remoteEndPoint.Port != LinkProtocol.MdnsPort;

        foreach (MdnsQuestion question in query.Questions)
        {
            if (question.CleanClass is not (MdnsPacket.ClassIn or MdnsPacket.ClassAny))
            {
                continue;
            }

            if (question.UnicastRequested)
            {
                anyUnicast = true;
            }

            if (MdnsPacket.LabelsEqualIgnoreCase(question.Labels, MetaServiceLabels)
                && question.Type is MdnsPacket.TypePtr or MdnsPacket.TypeAny)
            {
                answers.Add(new MdnsResourceRecord(
                    MetaServiceLabels,
                    MdnsPacket.TypePtr,
                    MdnsPacket.ClassIn,
                    DefaultTtlSeconds,
                    ptrToServiceTypeRData));
            }
            else if (MdnsPacket.LabelsEqualIgnoreCase(question.Labels, serviceTypeLabels)
                && question.Type is MdnsPacket.TypePtr or MdnsPacket.TypeAny)
            {
                answers.Add(CreatePtrRecord(DefaultTtlSeconds));
                additionals.Add(CreateSrvRecord(DefaultTtlSeconds));
                additionals.Add(CreateTxtRecord(DefaultTtlSeconds));
                foreach (IPAddress ip in service.Addresses)
                {
                    additionals.Add(CreateARecord(ip, DefaultTtlSeconds));
                }
            }
            else if (MdnsPacket.LabelsEqualIgnoreCase(question.Labels, instanceLabels))
            {
                if (question.Type is MdnsPacket.TypeSrv or MdnsPacket.TypeAny)
                {
                    answers.Add(CreateSrvRecord(DefaultTtlSeconds));
                    foreach (IPAddress ip in service.Addresses)
                    {
                        additionals.Add(CreateARecord(ip, DefaultTtlSeconds));
                    }
                }

                if (question.Type is MdnsPacket.TypeTxt or MdnsPacket.TypeAny)
                {
                    answers.Add(CreateTxtRecord(DefaultTtlSeconds));
                }
            }
            else if (MdnsPacket.LabelsEqualIgnoreCase(question.Labels, hostLabels)
                && question.Type is MdnsPacket.TypeA or MdnsPacket.TypeAny)
            {
                foreach (IPAddress ip in service.Addresses)
                {
                    answers.Add(CreateARecord(ip, DefaultTtlSeconds));
                }
            }
        }

        if (answers.Count == 0)
        {
            return null;
        }

        ushort responseId = legacyUnicast ? query.TransactionId : (ushort)0;
        byte[] packet = MdnsPacket.BuildResponse(responseId, answers, additionals.Count > 0 ? additionals : null);
        return (packet, legacyUnicast || anyUnicast);
    }

    private async Task RunAsync()
    {
        CancellationToken ct = lifetime.Token;
        Task announceTask = AnnounceLoopAsync(ct);
        Task receiveTask = ReceiveLoopAsync(ct);
        await Task.WhenAll(announceTask, receiveTask).ConfigureAwait(false);
    }

    private async Task AnnounceLoopAsync(CancellationToken ct)
    {
        byte[] announcement = BuildAnnouncementPacket(DefaultTtlSeconds);
        for (int attempt = 0; attempt < 3 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                await transport.SendMulticastAsync(announcement, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                log($"mDNS announcement send failed: {ex.Message}");
            }

            if (attempt == 2)
            {
                break;
            }

            try
            {
                if (repeatAnnouncementDelay > TimeSpan.Zero)
                {
                    await Task.Delay(repeatAnnouncementDelay, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            (byte[] Payload, IPEndPoint RemoteEndPoint)? received;
            try
            {
                received = await transport.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                log($"mDNS receive error: {ex.Message}");
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            if (received is null)
            {
                break;
            }

            if (!MdnsPacket.TryParseQuery(received.Value.Payload, out MdnsQuery query))
            {
                continue;
            }

            var response = BuildQueryResponse(query, received.Value.RemoteEndPoint);
            if (response is null)
            {
                continue;
            }

            try
            {
                if (response.Value.Unicast)
                {
                    await transport.SendUnicastAsync(response.Value.Packet, received.Value.RemoteEndPoint, ct).ConfigureAwait(false);
                }
                else
                {
                    await transport.SendMulticastAsync(response.Value.Packet, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                log($"mDNS response send failed: {ex.Message}");
            }
        }
    }

    private MdnsResourceRecord CreatePtrRecord(uint ttl) =>
        new(serviceTypeLabels, MdnsPacket.TypePtr, MdnsPacket.ClassIn, ttl, ptrToInstanceRData);

    private MdnsResourceRecord CreateSrvRecord(uint ttl) =>
        new(instanceLabels, MdnsPacket.TypeSrv, UniqueRecordClass(ttl), ttl, srvRData);

    private MdnsResourceRecord CreateTxtRecord(uint ttl) =>
        new(instanceLabels, MdnsPacket.TypeTxt, UniqueRecordClass(ttl), ttl, txtRData);

    private MdnsResourceRecord CreateARecord(IPAddress ip, uint ttl) =>
        new(hostLabels, MdnsPacket.TypeA, UniqueRecordClass(ttl), ttl, MdnsPacket.EncodeARData(ip));

    private static ushort UniqueRecordClass(uint ttl) =>
        ttl == GoodbyeTtlSeconds
            ? MdnsPacket.ClassIn
            : (ushort)(MdnsPacket.ClassIn | MdnsPacket.CacheFlushFlag);

    internal static void DefaultLog(string message)
    {
        Trace.TraceWarning(message);
        Debug.WriteLine(message);
    }
}
