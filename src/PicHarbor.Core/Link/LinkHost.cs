using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Platform;

namespace PicHarbor.Core.Link;

/// <summary>Settings for a computer that is waiting for a phone.</summary>
public sealed class LinkHostOptions
{
    /// <summary>Archive directory that receives the photos. Empty while the user has not chosen one.</summary>
    public string ArchiveRoot { get; set; } = "";

    /// <summary>Folder layout used for newly received files.</summary>
    public OrganizeScheme Scheme { get; set; } = OrganizeScheme.Month;

    /// <summary>Place each phone in its own folder inside the archive.</summary>
    public bool GroupByDevice { get; set; }

    /// <summary>Name shown to the phone. The computer name is used when this is empty.</summary>
    public string? ComputerName { get; init; }

    /// <summary>TCP port. Zero asks the system for a free port.</summary>
    public int Port { get; init; }

    /// <summary>Send a UDP announcement on the local network.</summary>
    public bool Beacon { get; init; } = true;

    /// <summary>
    /// Advertise the LiveLink service over Bonjour/mDNS (<c>_picharbor._tcp.local</c>) while listening.
    /// When <see langword="null"/>, follows <see cref="Beacon"/>.
    /// </summary>
    public bool? Mdns { get; init; }

    /// <summary>Optional transport factory override for mDNS tests.</summary>
    internal Func<IMdnsTransport>? MdnsTransportFactory { get; init; }

    /// <summary>Optional log sink for mDNS diagnostics.</summary>
    internal Action<string>? MdnsLog { get; init; }

    /// <summary>Optional delay between initial mDNS announcements (defaults to 1 second).</summary>
    internal TimeSpan? MdnsRepeatAnnouncementDelay { get; init; }

    /// <summary>Android identity already saved for FTP. A different phone must not replace it.</summary>
    public string? AndroidBaselineId { get; set; }

    /// <summary>Use this pairing code instead of a random one. Intended for tests.</summary>
    public string? FixedCode { get; init; }

    /// <summary>Keep the certificate only in memory. Intended for tests.</summary>
    public bool EphemeralCertificate { get; init; }

    /// <summary>Optional staging root override for isolated tests.</summary>
    internal string? StagingRootOverride { get; init; }

    /// <summary>Optional link state directory override for isolated persistence/restart tests.</summary>
    internal string? StateDirectoryOverride { get; init; }

    /// <summary>Optional idle timeout before an active transfer without phone traffic is marked interrupted.</summary>
    internal TimeSpan? TransferIdleTimeout { get; init; }
}

/// <summary>Listens for a paired phone and copies photos into the archive.</summary>
public sealed class LinkHost : IAsyncDisposable
{
    private const int MaxManifest = 32 * 1024 * 1024;
    private const int MaxChunk = 8 * 1024 * 1024;
    private static readonly TimeSpan DefaultTransferIdleTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DefaultStagingRetention = TimeSpan.FromDays(7);
    private readonly LinkHostOptions options;
    private readonly TcpListener listener;
    private readonly X509Certificate2 certificate;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<string, PairedDevice> devices = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> sessions = new(StringComparer.Ordinal);
    private readonly string stagingRoot;
    private readonly string stateDirectory;
    private readonly bool persistState;
    private readonly TimeSpan transferIdleTimeout;
    private readonly LinkDesk desk = new();
    private readonly ConcurrentDictionary<string, bool> scopePeers = new();
    private readonly ConcurrentDictionary<string, LinkCatalogRequest> catalogRequests = new();
    private readonly ConcurrentDictionary<string, LinkCatalogReport> catalogs = new();
    private long catalogRevision;
    private readonly ConcurrentDictionary<string, ArchiveTarget> transferTargets = new();
    private ArchiveTarget CurrentTarget() => new(options.ArchiveRoot, options.Scheme, options.GroupByDevice);
    private ArchiveTarget TargetFor(string id) => transferTargets.GetValueOrDefault(id) ?? CurrentTarget();
    private readonly ConcurrentDictionary<string, string> transferStates = new();
    /// <summary>Last transfer phase/result for one remembered phone.</summary>
    public string? TransferStatus(string pairingId) => transferStates.GetValueOrDefault(pairingId);
    private void TransferStatus(string pairingId, string text)
    {
        transferStates[pairingId] = text;
        Changed?.Invoke();
    }

    private readonly ConcurrentDictionary<string, string> peerModels = new(StringComparer.Ordinal);
    private readonly object transferSync = new();
    private LinkTransferSnapshot? activeTransfer;
    private int priorRunCopied;
    private DateTimeOffset lastTransferActivityAt = DateTimeOffset.MinValue;
    private DateTimeOffset lastSpeedSampleAt = DateTimeOffset.MinValue;
    private long lastSpeedSampleBytes;

    /// <summary>Latest wireless transfer snapshot (running, completed, or failed) for Task Center / Task Dock.</summary>
    public LinkTransferSnapshot? ActiveTransfer
    {
        get { lock (transferSync) return activeTransfer; }
    }

    /// <summary>Raised whenever a wireless transfer starts, progresses, completes, or fails.</summary>
    public event Action<LinkTransferSnapshot>? TransferProgressChanged;

    /// <summary>Remembered devices, including offline pairings.</summary>
    public IReadOnlyList<LinkKnownPeer> KnownPeers => devices.Values.Select(device =>
    {
        var online = OnlinePeers.FirstOrDefault(peer => peer.PairingId == device.Id);
        string? archiveId = online?.ArchiveId ?? device.ArchiveId;
        bool isTemp = online is not null ? online.IsTemporary : string.IsNullOrWhiteSpace(archiveId);
        string? detCode = LinkDesk.TryExtractDeterministicCode(archiveId);
        return new LinkKnownPeer(
            device.Id,
            online?.Name ?? device.Name,
            device.Platform,
            archiveId,
            online is not null,
            online is not null && (!string.IsNullOrWhiteSpace(archiveId) || online.IsTemporary),
            scopePeers.GetValueOrDefault(device.Id),
            isTemp,
            detCode);
    }).OrderByDescending(peer => peer.Online).ThenBy(peer => peer.Name).ToList();

    /// <summary>Latest preview for the current requested revision, if ready.</summary>
    public LinkCatalogReport? Catalog(string pairingId) => catalogs.TryGetValue(pairingId, out var report)
        && catalogRequests.TryGetValue(pairingId, out var request) && request.Revision == report.Revision ? report : null;
    /// <summary>Ask the phone to refresh its authorized media inventory and preview.</summary>
    public void RequestCatalog(string pairingId, LinkScopeSpec scope)
    {
        if (scope.Validate() is { } error) throw new ArgumentException(error);
        catalogRequests[pairingId] = new LinkCatalogRequest(Interlocked.Increment(ref catalogRevision), scope.ToWire());
    }

    private readonly ConcurrentDictionary<string, SessionRun> runs = new(StringComparer.Ordinal);
    private MdnsBroadcaster? mdnsBroadcaster;
    private int disposed;
    private int attempts;
    private string code;
    private DateTimeOffset codeExpires;

    private LinkHost(LinkHostOptions options, TcpListener listener, X509Certificate2 certificate, IEnumerable<PairedDevice> known, string stateDirectory, bool persistState)
    {
        this.options = options;
        this.listener = listener;
        this.certificate = certificate;
        this.stateDirectory = stateDirectory;
        this.persistState = persistState;
        transferIdleTimeout = options.TransferIdleTimeout ?? DefaultTransferIdleTimeout;
        foreach (var device in known)
        {
            devices[device.Id] = device;
        }

        stagingRoot = !string.IsNullOrWhiteSpace(options.StagingRootOverride)
            ? options.StagingRootOverride!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "link-staging");
        Directory.CreateDirectory(stagingRoot);
        code = string.IsNullOrWhiteSpace(options.FixedCode) ? NewCode() : options.FixedCode.Trim();
        codeExpires = DateTimeOffset.UtcNow.AddMinutes(2);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Fingerprint = LinkBytes.Hex(SHA256.HashData(certificate.RawData));
        Addresses = ListAddresses();
        QrText = BuildQr(LinkDesk.PreferredHost(Addresses));
    }

    /// <summary>TCP port the phone connects to.</summary>
    public int Port { get; }

    /// <summary>SHA-256 of the computer certificate, as lowercase hex.</summary>
    public string Fingerprint { get; }

    /// <summary>Current six-digit pairing code.</summary>
    public string Code => code;

    /// <summary>Private addresses embedded in the QR code.</summary>
    public IReadOnlyList<string> Addresses { get; }

    /// <summary>Text encoded by the QR code.</summary>
    public string QrText { get; private set; }

    /// <summary>True while Bonjour/mDNS service advertisement is active.</summary>
    public bool IsMdnsActive => mdnsBroadcaster?.IsActive == true;

    /// <summary>Bonjour/mDNS service descriptor currently advertised, or <see langword="null"/> if inactive.</summary>
    public MdnsServiceInfo? MdnsService => mdnsBroadcaster?.Service;

    /// <summary>Raised when the code, QR text, or a status line changes.</summary>
    public event Action<string>? Status;

    /// <summary>Raised when the online list or a request changes.</summary>
    public event Action? Changed;

    /// <summary>Raised when a phone asks this computer to receive files.</summary>
    public event Action<LinkOffer>? OfferArrived;

    /// <summary>Phones that have checked in recently.</summary>
    public IReadOnlyList<LinkPeer> OnlinePeers => desk.Online(DateTimeOffset.UtcNow);

    /// <summary>Requests waiting for someone to confirm.</summary>
    public IReadOnlyList<LinkOffer> OpenOffers => desk.PendingForAll(DateTimeOffset.UtcNow);

    /// <summary>Store the UDID read over the cable. The phone writes the file itself.</summary>
    public void NoteIphoneUdid(string? udid) => desk.NoteIphoneUdid(udid);

    /// <summary>Result for the manual iPhone identity button.</summary>
    public LinkWriteOutcome IphoneWriteOutcome(string pairingId) => desk.IphoneWriteOutcome(pairingId, DateTimeOffset.UtcNow);

    /// <summary>Confirm a request from the computer side.</summary>
    public bool AcceptOffer(string offerId, string pairingId)
    {
        LinkOffer? pending = desk.Find(offerId, DateTimeOffset.UtcNow);
        bool accepted = pending?.Direction == "phone-to-computer" && desk.Accept(offerId, pairingId, DateTimeOffset.UtcNow);
        if (accepted)
        {
            transferTargets[pairingId] = CurrentTarget();
            StartTransferTracking(pairingId, pending!.Direction, pending.Count, pending.IsTemporary);
            TransferStatus(pairingId, pending.IsTemporary ? "已确认（临时设备通道），正在准备接收。" : "已确认，正在准备接收。");
            Changed?.Invoke();
        }

        return accepted;
    }

    /// <summary>Decline a request from the computer side.</summary>
    public void RejectOffer(string offerId, string pairingId)
    {
        if (desk.Find(offerId, DateTimeOffset.UtcNow)?.PairingId != pairingId) return;
        FinishRun(pairingId);
        FinishTransferTracking(pairingId, LinkTransferState.Stopped, errorMessage: null);
        desk.Reject(offerId, pairingId);
        TransferStatus(pairingId, "备份已取消，可重新发起。");
        Changed?.Invoke();
    }

    /// <summary>Stops an active or interrupted wireless transfer from the computer side, preserving cumulative counts.</summary>
    public void StopTransfer(string? pairingId = null)
    {
        string? targetPairing = pairingId;
        if (string.IsNullOrWhiteSpace(targetPairing))
        {
            lock (transferSync) targetPairing = activeTransfer?.PairingId;
        }
        if (string.IsNullOrWhiteSpace(targetPairing)) return;

        FinishRun(targetPairing);
        FinishTransferTracking(targetPairing, LinkTransferState.Stopped, errorMessage: null);
        TransferStatus(targetPairing, "备份已停止，可重新发起。");
        Changed?.Invoke();
    }

    /// <summary>True when <paramref name="pairingId"/> currently has an accepted offer allowing uploads.</summary>
    public bool IsUploadAllowed(string pairingId) => desk.UploadAllowed(pairingId, DateTimeOffset.UtcNow);

    /// <summary>Marks an active wireless transfer as interrupted (resumable) without clearing counts or revoking upload permission.</summary>
    public void MarkTransferInterrupted(string pairingId)
    {
        LinkTransferSnapshot? snap = null;
        lock (transferSync)
        {
            if (activeTransfer is null || activeTransfer.PairingId != pairingId) return;
            if (activeTransfer.State is not (LinkTransferState.Running or LinkTransferState.Resuming)) return;
            snap = activeTransfer with
            {
                IsRunning = false,
                IsCompleted = false,
                IsFailed = false,
                SpeedBytesPerSecond = 0,
                FinishedAt = null,
                State = LinkTransferState.Interrupted,
            };
            activeTransfer = snap;
            PersistActiveTransferLocked();
        }
        if (snap is not null)
        {
            TransferStatus(pairingId, "传输已中断，重连后可继续续传。");
            TransferProgressChanged?.Invoke(snap);
        }
    }

    /// <summary>Unpairs a remembered device, removes its active sessions/offers, and deletes its staging <c>.part</c> files.</summary>
    public bool RemovePairing(string pairingId)
    {
        if (string.IsNullOrWhiteSpace(pairingId)) return false;
        bool existed = devices.TryRemove(pairingId, out _);
        foreach (var pair in sessions.Where(p => string.Equals(p.Value, pairingId, StringComparison.Ordinal)).ToList())
        {
            sessions.TryRemove(pair.Key, out _);
        }
        scopePeers.TryRemove(pairingId, out _);
        catalogRequests.TryRemove(pairingId, out _);
        catalogs.TryRemove(pairingId, out _);
        peerModels.TryRemove(pairingId, out _);
        transferStates.TryRemove(pairingId, out _);
        FinishRun(pairingId);
        desk.Forget(pairingId);

        LinkTransferSnapshot? stopped = null;
        lock (transferSync)
        {
            if (activeTransfer is not null && activeTransfer.PairingId == pairingId)
            {
                stopped = activeTransfer with
                {
                    IsRunning = false,
                    IsCompleted = false,
                    IsFailed = false,
                    SpeedBytesPerSecond = 0,
                    FinishedAt = DateTimeOffset.UtcNow,
                    State = LinkTransferState.Stopped,
                };
                activeTransfer = stopped;
                ClearPersistedTransferLocked();
            }
        }

        if (existed) SaveDevices();
        CleanupDeviceStagingFiles(pairingId);
        if (stopped is not null) TransferProgressChanged?.Invoke(stopped);
        Changed?.Invoke();
        return existed;
    }

    /// <summary>Deletes expired <c>.part</c> files under <c>link-staging</c> that have not been modified within <paramref name="maxAge"/> (default 7 days).</summary>
    public int CleanupStaleStagingFiles(TimeSpan? maxAge = null, DateTimeOffset? now = null)
    {
        if (!Directory.Exists(stagingRoot)) return 0;
        DateTime cutoffUtc = ((now ?? DateTimeOffset.UtcNow) - (maxAge ?? DefaultStagingRetention)).UtcDateTime;
        int deleted = 0;
        foreach (string file in Directory.EnumerateFiles(stagingRoot, "*.part"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                {
                    File.Delete(file);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return deleted;
    }

    /// <summary>Deletes all staging <c>.part</c> files belonging to <paramref name="pairingId"/>.</summary>
    public int CleanupDeviceStagingFiles(string pairingId)
    {
        if (string.IsNullOrWhiteSpace(pairingId) || !Directory.Exists(stagingRoot)) return 0;
        string prefix = pairingId + "-";
        int deleted = 0;
        foreach (string file in Directory.EnumerateFiles(stagingRoot, "*.part"))
        {
            string fileName = Path.GetFileName(file);
            if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return deleted;
    }

    /// <summary>Ask an online phone to back up a scope. The phone confirms before any file moves.</summary>
    public LinkOffer? AskPhone(string pairingId, string scope, int count)
    {
        if (scope.StartsWith("scope2:", StringComparison.Ordinal) && !scopePeers.GetValueOrDefault(pairingId)) return null;
        LinkOffer? offer = desk.CreateOffer(pairingId, "computer-to-phone", scope, count, DateTimeOffset.UtcNow);
        if (offer is not null)
        {
            TransferStatus(pairingId, "正在等待手机确认。");
            Changed?.Invoke();
        }

        return offer;
    }

    /// <summary>Replace the pairing code so a newly shown QR stays valid for two minutes.</summary>
    public void RefreshPairingCode()
    {
        if (options.FixedCode is not null)
        {
            return;
        }

        code = NewCode();
        attempts = 0;
        codeExpires = DateTimeOffset.UtcNow.AddMinutes(2);
        QrText = BuildQr(LinkDesk.PreferredHost(Addresses));
        Report("配对码已更新。");
    }

    /// <summary>Point later copies at this archive. Listening does not require a folder.</summary>
    public void UseArchive(string? path, OrganizeScheme scheme, bool groupByDevice)
    {
        options.ArchiveRoot = path?.Trim() ?? "";
        options.Scheme = scheme;
        options.GroupByDevice = groupByDevice;
        if (!string.IsNullOrWhiteSpace(options.ArchiveRoot))
        {
            Directory.CreateDirectory(options.ArchiveRoot);
        }
    }

    /// <summary>Android codes already bound to a pairing key, without the <c>android:</c> prefix.</summary>
    public IReadOnlyList<string> BoundAndroidCodes() =>
        devices.Values
            .Select(device => device.ArchiveId)
            .Where(id => !string.IsNullOrWhiteSpace(id) && id.StartsWith("android:", StringComparison.OrdinalIgnoreCase))
            .Select(id => id!["android:".Length..])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Look up a request. An unanswered request older than two minutes is already gone.</summary>
    public LinkOffer? FindOffer(string offerId) => desk.Find(offerId, DateTimeOffset.UtcNow);

    /// <summary>Raised when a phone presents an identity that is not the one bound to its key.</summary>
    public event Action<string>? IdentityConflict;

    /// <summary>Starts listening.</summary>
    public static LinkHost Start(LinkHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.IsNullOrWhiteSpace(options.ArchiveRoot))
        {
            Directory.CreateDirectory(options.ArchiveRoot);
        }
        string stateDir = !string.IsNullOrWhiteSpace(options.StateDirectoryOverride)
            ? options.StateDirectoryOverride!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "link");
        bool persistState = !options.EphemeralCertificate || !string.IsNullOrWhiteSpace(options.StateDirectoryOverride);
        var certificate = LoadCertificate(options.EphemeralCertificate, stateDir);
        var known = persistState ? LoadDevices(stateDir) : [];
        var listener = Listen(options, stateDir);
        var host = new LinkHost(options, listener, certificate, known, stateDir, persistState);
        host.CleanupStaleStagingFiles();
        host.RestorePersistedTransfer();
        _ = host.AcceptLoop();
        _ = host.TransferWatchdogLoop();
        _ = host.StagingCleanupLoop();
        if (options.Beacon)
        {
            _ = host.BeaconLoop();
        }

        if (options.Mdns ?? options.Beacon)
        {
            host.mdnsBroadcaster = MdnsBroadcaster.TryStartForLinkHost(
                computerName: host.ComputerName(),
                port: host.Port,
                fingerprint: host.Fingerprint,
                transportFactory: options.MdnsTransportFactory,
                log: options.MdnsLog,
                repeatAnnouncementDelay: options.MdnsRepeatAnnouncementDelay);
        }

        host.Report("正在等待手机连接。");
        return host;
    }

    /// <summary>Stops listening and closes the port.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        MdnsBroadcaster? broadcaster = Interlocked.Exchange(ref mdnsBroadcaster, null);
        if (broadcaster is not null)
        {
            try
            {
                await broadcaster.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (options.MdnsLog ?? MdnsBroadcaster.DefaultLog)($"mDNS broadcast stop failed: {ex.Message}");
            }
        }

        lifetime.Cancel();
        listener.Stop();
        foreach (string key in runs.Keys.ToList())
        {
            if (runs.TryRemove(key, out SessionRun? run))
            {
                lock (run.Gate)
                {
                    run.Dispose();
                }
            }
        }
        certificate.Dispose();
        lifetime.Dispose();
    }

    private async Task AcceptLoop()
    {
        while (!lifetime.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            _ = Task.Run(() => Handle(client), CancellationToken.None);
        }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                await using var raw = client.GetStream();
                await using var ssl = new SslStream(raw, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
                }, lifetime.Token).ConfigureAwait(false);
                var request = await LinkRequest.ReadAsync(ssl, MaxManifest, lifetime.Token).ConfigureAwait(false);
                await Dispatch(ssl, request).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Report(ex.Message);
            }
        }
    }

    private async Task Dispatch(Stream stream, LinkRequest request)
    {
        RotateCode();
        switch (request.Method + " " + request.Path)
        {
            case "GET /v1/info":
                await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { v = LinkProtocol.Version, name = ComputerName(), fp = Fingerprint, port = Port, hosts = Addresses }), lifetime.Token).ConfigureAwait(false);
                return;
            case "POST /v1/pair":
                await Pair(stream, request).ConfigureAwait(false);
                return;
            case "POST /v1/session":
                await Session(stream, request).ConfigureAwait(false);
                return;
            case "POST /v1/manifest":
                await Manifest(stream, request).ConfigureAwait(false);
                return;
            case "GET /v1/catalog":
                await CatalogExchange(stream, request, false).ConfigureAwait(false);
                return;
            case "POST /v1/catalog":
                await CatalogExchange(stream, request, true).ConfigureAwait(false);
                return;
            case "POST /v1/hello":
                await Hello(stream, request).ConfigureAwait(false);
                return;
            case "POST /v1/offers":
                await CreateOffer(stream, request).ConfigureAwait(false);
                return;
            case "GET /v1/offers":
                await ListOffers(stream, request).ConfigureAwait(false);
                return;
        }

        if (request.Method == "POST" && request.Path.StartsWith("/v1/offers/", StringComparison.Ordinal))
        {
            await AnswerOffer(stream, request).ConfigureAwait(false);
            return;
        }

        if (request.Method == "PUT" && request.Path.StartsWith("/v1/blobs/", StringComparison.Ordinal))
        {
            await Blob(stream, request).ConfigureAwait(false);
            return;
        }

        await LinkResponses.WriteAsync(stream, 404, "Not Found", """{"error":"not_found"}""", lifetime.Token).ConfigureAwait(false);
    }

    private async Task Pair(Stream stream, LinkRequest request)
    {
        var body = JsonSerializer.Deserialize<PairBody>(request.Body, LinkJson.Options);
        if (body is null || !LinkProtocol.IsSafeId(body.DeviceId) || string.IsNullOrWhiteSpace(body.Nonce) || string.IsNullOrWhiteSpace(body.PublicKey))
        {
            await LinkResponses.WriteAsync(stream, 400, "Bad Request", """{"error":"bad_pair"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string expected = LinkProtocol.PairMac(code, body.DeviceId, body.Nonce, Fingerprint);
        if (!LinkBytes.FixedTimeEquals(expected, body.Mac ?? ""))
        {
            if (Interlocked.Increment(ref attempts) >= 5)
            {
                code = NewCode();
                attempts = 0;
                codeExpires = DateTimeOffset.UtcNow.AddMinutes(2);
                QrText = BuildQr(LinkDesk.PreferredHost(Addresses));
                Report("配对码已更换。");
            }

            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"bad_code"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        var device = new PairedDevice(body.DeviceId, body.DeviceName ?? "手机", body.Platform ?? "phone", body.PublicKey);
        devices[body.DeviceId] = device;
        SaveDevices();
        string token = Issue(body.DeviceId);
        Report($"已连接 {device.Name}。");
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { token, name = ComputerName(), fp = Fingerprint }), lifetime.Token).ConfigureAwait(false);
    }

    private async Task Session(Stream stream, LinkRequest request)
    {
        var body = JsonSerializer.Deserialize<SessionBody>(request.Body, LinkJson.Options);
        if (body is null || !devices.TryGetValue(body.DeviceId ?? "", out var device) || string.IsNullOrWhiteSpace(body.Nonce) || string.IsNullOrWhiteSpace(body.Signature))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"unknown_device"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (!Verify(device.PublicKey, body.Nonce, body.Signature))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"bad_signature"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string token = Issue(device.Id);
        Report($"已重新连接 {device.Name}。");
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { token, name = ComputerName() }), lifetime.Token).ConfigureAwait(false);
    }

    private async Task Hello(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        var body = JsonSerializer.Deserialize<HelloBody>(request.Body, LinkJson.Options);
        scopePeers[device.Id] = body?.Capabilities?.Contains("scope2", StringComparer.Ordinal) == true && body.Capabilities.Contains("catalog2", StringComparer.Ordinal);
        string peerName = body?.Name ?? device.Name;
        string peerPlatform = body?.Platform ?? device.Platform;
        string peerModel = !string.IsNullOrWhiteSpace(body?.Model) ? body!.Model!.Trim() : peerName;
        peerModels[device.Id] = peerModel;

        var state = LinkDesk.Classify(body?.ArchiveId, body?.Unreadable == true);
        LinkHelloResult result = desk.Hello(device.Id, peerName, peerPlatform, body?.ArchiveId, state, body?.Directory == true, false, DateTimeOffset.UtcNow, peerModel);
        if (result.ArchiveId is not null && !result.IsTemporary)
        {
            RememberArchive(device, result.ArchiveId);
            TryPromoteOrMergeIdentityInArchive(peerPlatform, peerModel, peerName, result.ArchiveId, result.MigratedFromArchiveId);
        }

        if (result.Conflict)
        {
            IdentityConflict?.Invoke(result.ArchiveId ?? "");
        }

        Changed?.Invoke();
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new
        {
            archiveId = result.ArchiveId,
            deliver = result.Deliver,
            conflict = result.Conflict,
            temporary = result.IsTemporary,
            temporaryArchiveId = result.TemporaryArchiveId,
            capabilities = new[] { "scope2", "catalog2" }
        }), lifetime.Token).ConfigureAwait(false);
    }

    private async Task CatalogExchange(Stream stream, LinkRequest request, bool post)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", "{}", lifetime.Token).ConfigureAwait(false);
            return;
        }
        var pending = catalogRequests.GetOrAdd(device.Id, _ => new LinkCatalogRequest(Interlocked.Increment(ref catalogRevision), new LinkScopeSpec().ToWire()));
        if (post)
        {
            var report = JsonSerializer.Deserialize<LinkCatalogReport>(request.Body, LinkJson.Options);
            if (report is not null && report.Revision == pending.Revision && !string.IsNullOrWhiteSpace(report.TimeZone) && report.Albums is not null && report.Albums.Length <= 10000 && report.Count >= 0 && report.Bytes >= 0 && report.UnknownSize >= 0 && report.UnknownDate >= 0)
            {
                catalogs[device.Id] = report;
                Changed?.Invoke();
            }
        }
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(pending), lifetime.Token).ConfigureAwait(false);
    }

    private async Task CreateOffer(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(options.ArchiveRoot))
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"no_archive"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        var body = JsonSerializer.Deserialize<OfferBody>(request.Body, LinkJson.Options);
        bool isInterrupted;
        lock (transferSync)
        {
            isInterrupted = activeTransfer is not null
                && activeTransfer.PairingId == device.Id
                && activeTransfer.State == LinkTransferState.Interrupted;
        }
        LinkOffer? offer = desk.CreateOffer(device.Id, "phone-to-computer", body?.Scope ?? "all", body?.Count ?? 0, DateTimeOffset.UtcNow, replaceAccepted: isInterrupted);
        if (offer is null)
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"no_offer"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        Changed?.Invoke();
        OfferArrived?.Invoke(offer);
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(offer), lifetime.Token).ConfigureAwait(false);
    }

    private async Task ListOffers(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!scopePeers.GetValueOrDefault(device.Id))
        {
            // Reconnecting after a downgrade must not turn a pending rich scope into all media.
            foreach (var offer in desk.Pending(device.Id, now).Where(offer => offer.Scope.StartsWith("scope2:", StringComparison.Ordinal)))
            {
                desk.Reject(offer.Id, device.Id);
                TransferStatus(device.Id, "手机版本不支持该范围，请更新手机端后重新发起。");
            }
        }
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { offers = desk.Pending(device.Id, now), upload = desk.UploadAllowed(device.Id, now) }), lifetime.Token).ConfigureAwait(false);
    }

    private async Task AnswerOffer(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string tail = request.Path["/v1/offers/".Length..];
        string id = tail.Split('/')[0];
        var addressed = desk.Find(id, DateTimeOffset.UtcNow);
        if (addressed is null || addressed.PairingId != device.Id)
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"expired"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }
        bool accept = tail.EndsWith("/accept", StringComparison.Ordinal);
        bool finish = tail.EndsWith("/finish", StringComparison.Ordinal);
        if (accept)
        {
            if (desk.Find(id, DateTimeOffset.UtcNow)?.Direction != "computer-to-phone" || !desk.Accept(id, device.Id, DateTimeOffset.UtcNow))
            {
                await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"expired"}""", lifetime.Token).ConfigureAwait(false);
                return;
            }

            Changed?.Invoke();
            transferTargets[device.Id] = CurrentTarget();
            StartTransferTracking(device.Id, addressed.Direction, addressed.Count, addressed.IsTemporary);
            TransferStatus(device.Id, addressed.IsTemporary ? "手机已确认（临时设备通道），正在准备媒体。" : "手机已确认，正在准备媒体。 ");
            await LinkResponses.WriteAsync(stream, 200, "OK", """{"ok":true}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (finish)
        {
            var outcome = request.Body.Length == 0 ? null : JsonSerializer.Deserialize<FinishBody>(request.Body, LinkJson.Options);
            var completed = runs.GetValueOrDefault(device.Id);
            FinishRun(device.Id);
            bool failed = outcome?.Success == false;
            string? errMsg = failed ? (outcome?.Error ?? "手机读取或传输失败，请刷新后重试。") : null;
            FinishTransferTracking(device.Id, failed ? LinkTransferState.Failed : LinkTransferState.Completed, errMsg);
            string text = failed ? "备份未完成：" + errMsg
                : $"备份完成：接收 {completed?.Files ?? 0} 个新文件，{(completed?.Bytes ?? 0) / 1048576.0:F1} MB；已有内容已跳过。";
            TransferStatus(device.Id, text);
            Report(text);
            Changed?.Invoke();
            await LinkResponses.WriteAsync(stream, 200, "OK", """{"ok":true}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        desk.Reject(id, device.Id);
        TransferStatus(device.Id, "备份请求已拒绝。");
        Changed?.Invoke();
        await LinkResponses.WriteAsync(stream, 200, "OK", """{"ok":true}""", lifetime.Token).ConfigureAwait(false);
    }

    private async Task Manifest(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        var target = TargetFor(device.Id);
        if (string.IsNullOrWhiteSpace(target.Root))
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"no_archive"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (!desk.UploadAllowed(device.Id, DateTimeOffset.UtcNow))
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"need_accept"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string archiveId = desk.EffectiveArchiveId(device.Id) ?? "";
        var body = JsonSerializer.Deserialize<ManifestBody>(request.Body, LinkJson.Options);
        if (!string.IsNullOrWhiteSpace(body?.Model))
        {
            peerModels[device.Id] = body!.Model!.Trim();
        }
        var need = new List<string>();
        var have = new List<string>();
        if (DeviceCodeIdentity.IsTemporaryDeviceId(archiveId))
        {
            DeviceIdentityService.EnsureTemporaryDevice(target.Root, device.Platform, body?.Model ?? peerModels.GetValueOrDefault(device.Id) ?? device.Name);
        }
        using var journal = TransferJournal.Open(target.Root);
        journal.BindDevice(archiveId);
        if (!DeviceCodeIdentity.IsTemporaryDeviceId(archiveId))
        {
            journal.RegisterOrUpdateDevice(archiveId, device.Name, body?.Model, archiveId, device.Platform, DateTimeOffset.UtcNow);
        }
        long needBytes = 0;
        foreach (var item in body?.Items ?? [])
        {
            if (!LinkProtocol.IsSafeId(item.Id) || string.IsNullOrWhiteSpace(item.Name))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(item.Sha256) && journal.HasCompletedHash(item.Sha256, target.Root, crossDevice: true))
            {
                have.Add(item.Id);
                continue;
            }

            string source = SourcePath(archiveId, item);
            var remote = new RemoteFile(source, item.Size, FromUnix(item.Created));
            journal.EnsurePending(remote);
            var state = journal.GetState(source, item.Size);
            string? dest = journal.GetDestRelativePath(source, item.Size);
            bool stored = state == FileState.Done && dest is not null && File.Exists(Path.Combine(target.Root, dest));
            if (stored && !string.IsNullOrWhiteSpace(item.Sha256))
            {
                stored = string.Equals(Sha256(Path.Combine(target.Root, dest!)), item.Sha256, StringComparison.OrdinalIgnoreCase);
            }

            if (stored)
            {
                have.Add(item.Id);
            }
            else
            {
                need.Add(item.Id);
                needBytes += Math.Max(0, item.Size);
            }
        }

        UpdateTransferManifest(device.Id, need.Count + have.Count, have.Count, needBytes);
        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { need, have }), lifetime.Token).ConfigureAwait(false);
    }

    private async Task Blob(Stream stream, LinkRequest request)
    {
        if (!TrySession(request, out var device))
        {
            await LinkResponses.WriteAsync(stream, 401, "Unauthorized", """{"error":"sign_in"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        var target = TargetFor(device.Id);
        if (!desk.UploadAllowed(device.Id, DateTimeOffset.UtcNow) || string.IsNullOrWhiteSpace(target.Root))
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", """{"error":"need_accept"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string id = request.Path["/v1/blobs/".Length..];
        if (!LinkProtocol.IsSafeId(id))
        {
            await LinkResponses.WriteAsync(stream, 400, "Bad Request", """{"error":"bad_id"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (request.Body.Length > MaxChunk)
        {
            await LinkResponses.WriteAsync(stream, 413, "Payload Too Large", """{"error":"chunk"}""", lifetime.Token).ConfigureAwait(false);
            return;
        }

        string name = request.Headers.GetValueOrDefault("X-File-Name") ?? id;
        name = Path.GetFileName(Uri.UnescapeDataString(name));
        long size = long.Parse(request.Headers.GetValueOrDefault("X-Size") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        long offset = long.Parse(request.Headers.GetValueOrDefault("X-Offset") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        long created = long.Parse(request.Headers.GetValueOrDefault("X-Created") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        string sha = request.Headers.GetValueOrDefault("X-Sha256") ?? "";
        string staging = Path.Combine(stagingRoot, device.Id + "-" + id + ".part");
        Directory.CreateDirectory(stagingRoot);
        var info = new FileInfo(staging);
        long have = info.Exists ? info.Length : 0;
        if (offset != have)
        {
            await LinkResponses.WriteAsync(stream, 409, "Conflict", LinkJson.Text(new { received = have }), lifetime.Token).ConfigureAwait(false);
            return;
        }

        await using (var file = new FileStream(staging, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(request.Body, lifetime.Token).ConfigureAwait(false);
        }

        long received = new FileInfo(staging).Length;
        TransferStatus(device.Id, $"正在接收 {name}：{received:N0} / {size:N0} 字节");
        RecordTransferChunk(device.Id, name, request.Body.Length);
        bool complete = size > 0 && received == size;
        if (complete)
        {
            if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(Sha256(staging), sha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(staging);
                RecordTransferFileOutcome(device.Id, copied: false, failed: true, currentItem: name);
                await LinkResponses.WriteAsync(stream, 400, "Bad Request", """{"error":"hash"}""", lifetime.Token).ConfigureAwait(false);
                return;
            }

            try
            {
                Import(device, id, name, size, created, sha, staging, target);
                RecordTransferFileOutcome(device.Id, copied: true, failed: false, currentItem: name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                RecordTransferFileOutcome(device.Id, copied: false, failed: true, currentItem: name);
                TransferStatus(device.Id, $"保存 {name} 失败: {ex.Message}");
                Report($"保存 {name} 失败: {ex.Message}");
                await LinkResponses.WriteAsync(stream, 500, "Error", LinkJson.Text(new { error = "import", received }), lifetime.Token).ConfigureAwait(false);
                return;
            }

            Report($"已收到 {name}");
        }

        await LinkResponses.WriteAsync(stream, 200, "OK", LinkJson.Text(new { received, complete }), lifetime.Token).ConfigureAwait(false);
    }

    private void Import(PairedDevice device, string id, string name, long size, long created, string sha, string staging, ArchiveTarget target)
    {
        string? archiveId = desk.EffectiveArchiveId(device.Id);
        if (string.IsNullOrWhiteSpace(target.Root) || string.IsNullOrWhiteSpace(archiveId))
        {
            throw new InvalidOperationException("归档目录或设备身份还没有准备好。");
        }

        bool isTemporary = DeviceCodeIdentity.IsTemporaryDeviceId(archiveId);
        string? deviceFolderName = null;
        if (target.GroupByDevice)
        {
            deviceFolderName = isTemporary
                ? $"_temp_{DeviceCodeIdentity.NormalizeModelCode(peerModels.GetValueOrDefault(device.Id) ?? device.Name)}"
                : device.Name;
        }

        SessionRun run = GetOrCreateRun(device, archiveId, target);
        lock (run.Gate)
        {
            TransferJournal journal = run.Journal;
            if (!string.IsNullOrWhiteSpace(sha) && journal.HasCompletedHash(sha, target.Root, crossDevice: true))
            {
                File.Delete(staging);
                return;
            }

            string source = SourcePath(archiveId, id, name);
            var when = FromUnix(created);
            var remote = new RemoteFile(source, size, when);
            journal.EnsurePending(remote);
            journal.MarkInProgress(source, size, DateTimeOffset.UtcNow);
            string? existing = journal.GetDestRelativePath(source, size);
            var metadata = new ExifMetadataExtractor().Extract(staging);
            if (metadata.DateTimeOriginal is null && when is not null)
            {
                metadata = metadata with { DateTimeOriginal = when.Value.LocalDateTime };
            }

            string relative;
            if (existing is not null)
            {
                relative = existing;
            }
            else
            {
                string proposed = new DateFolderOrganizer().GetRelativeDestination(
                    remote, metadata, run.Scheme, deviceFolderName);
                relative = CollisionSuffix.Resolve(proposed, candidate =>
                    !run.UsedDestPaths.Contains(candidate) && !File.Exists(Path.Combine(target.Root, candidate)));
                run.UsedDestPaths.Add(relative);
            }

            string full = Path.Combine(target.Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            MoveIntoPlace(staging, full);
            journal.MarkDone(source, size, relative, metadata, DateTimeOffset.UtcNow, string.IsNullOrWhiteSpace(sha) ? Sha256(full) : sha);
            journal.RecordHistoryItem(run.SessionId, source, relative, size, DateTimeOffset.UtcNow, null);
            run.Files++;
            run.Bytes += size;
        }
    }

    private SessionRun GetOrCreateRun(PairedDevice device, string archiveId, ArchiveTarget target)
    {
        if (runs.TryGetValue(device.Id, out SessionRun? existing))
        {
            if (string.Equals(existing.Root, target.Root, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.ArchiveId, archiveId, StringComparison.Ordinal))
            {
                return existing;
            }

            if (runs.TryRemove(device.Id, out SessionRun? stale))
            {
                lock (stale.Gate)
                {
                    stale.Journal.CompleteBackupSession(stale.SessionId, stale.Files, stale.Bytes);
                    stale.Dispose();
                }
            }
        }

        return runs.GetOrAdd(device.Id, _ =>
        {
            if (DeviceCodeIdentity.IsTemporaryDeviceId(archiveId))
            {
                DeviceIdentityService.EnsureTemporaryDevice(target.Root, device.Platform, peerModels.GetValueOrDefault(device.Id) ?? device.Name);
            }
            TransferJournal journal = TransferJournal.Open(target.Root);
            journal.BindDevice(archiveId);
            string registered = DeviceCodeIdentity.IsTemporaryDeviceId(archiveId)
                ? archiveId
                : journal.RegisterOrUpdateDevice(archiveId, device.Name, peerModels.GetValueOrDefault(device.Id), archiveId, device.Platform, DateTimeOffset.UtcNow);
            OrganizeScheme? recorded = journal.GetOrganizeScheme();
            OrganizeScheme scheme = recorded ?? target.Scheme;
            if (recorded is null)
            {
                journal.SetOrganizeScheme(scheme);
            }

            long sessionId = journal.BeginBackupSession(archiveId, registered, null, DateTimeOffset.UtcNow);
            var used = new HashSet<string>(journal.GetUsedDestPaths(), StringComparer.OrdinalIgnoreCase);
            return new SessionRun(sessionId, target.Root, archiveId, scheme, journal, used);
        });
    }

    private void FinishRun(string pairingId)
    {
        desk.Complete(pairingId);
        transferTargets.TryRemove(pairingId, out _);
        if (!runs.TryRemove(pairingId, out SessionRun? run))
        {
            return;
        }

        lock (run.Gate)
        {
            run.Journal.CompleteBackupSession(run.SessionId, run.Files, run.Bytes);
            run.Dispose();
        }
    }

    private void RememberArchive(PairedDevice device, string archiveId)
    {
        foreach (string old in devices.Where(pair => pair.Value.ArchiveId == archiveId && pair.Key != device.Id).Select(pair => pair.Key).ToList())
        {
            devices.TryRemove(old, out _);
        }

        if (device.ArchiveId == archiveId) return;
        devices[device.Id] = device with { ArchiveId = archiveId };
        SaveDevices();
    }

    private bool TrySession(LinkRequest request, out PairedDevice device)
    {
        device = null!;
        string header = request.Headers.GetValueOrDefault("Authorization") ?? "";
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !sessions.TryGetValue(header[7..].Trim(), out string? id))
        {
            return false;
        }

        if (!devices.TryGetValue(id, out device!)) return false;
        desk.Touch(device.Id, DateTimeOffset.UtcNow);
        return true;
    }

    private string Issue(string deviceId)
    {
        string token = LinkBytes.Hex(RandomNumberGenerator.GetBytes(32));
        sessions[token] = deviceId;
        return token;
    }

    private static void MoveIntoPlace(string source, string destination)
    {
        try
        {
            File.Move(source, destination);
        }
        catch (IOException)
        {
            File.Copy(source, destination, overwrite: false);
            File.Delete(source);
        }
    }

    private bool Verify(string publicKey, string nonce, string signature)
    {
        try
        {
            byte[] point = Convert.FromBase64String(publicKey);
            byte[] sig = Convert.FromBase64String(signature);
            if (point.Length != 65 || point[0] != 4 || sig.Length != 64)
            {
                return false;
            }

            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[1..33], Y = point[33..65] },
            });
            return ecdsa.VerifyData(LinkProtocol.SessionMessage(nonce, Fingerprint), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private void RotateCode()
    {
        if (options.FixedCode is not null || DateTimeOffset.UtcNow < codeExpires)
        {
            return;
        }

        code = NewCode();
        attempts = 0;
        codeExpires = DateTimeOffset.UtcNow.AddMinutes(2);
        QrText = BuildQr(LinkDesk.PreferredHost(Addresses));
        Report("配对码已更新。");
    }

    private string BuildQr(string host)
    {
        string alts = string.Join(",", Addresses.Where(address => !string.Equals(address, host, StringComparison.Ordinal) && address != "127.0.0.1"));
        string text = $"picharbor://link?v=1&host={host}&port={Port}&fp={Fingerprint}&code={code}";
        return alts.Length == 0 ? text : text + "&alts=" + alts;
    }

    private string ComputerName() =>
        string.IsNullOrWhiteSpace(options.ComputerName) ? Environment.MachineName : options.ComputerName.Trim();

    private async Task BeaconLoop()
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        while (!lifetime.IsCancellationRequested)
        {
            try
            {
                foreach (string address in Addresses)
                {
                    byte[] payload = Encoding.UTF8.GetBytes(LinkJson.Text(new { v = LinkProtocol.Version, name = ComputerName(), host = address, hosts = Addresses, port = Port, fp = Fingerprint }));
                    await udp.SendAsync(payload, new IPEndPoint(IPAddress.Parse(LinkProtocol.BeaconGroup), LinkProtocol.BeaconPort), lifetime.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                if (lifetime.IsCancellationRequested)
                {
                    break;
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static List<string> ListAddresses()
    {
        var addresses = new List<string>();
        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                {
                    addresses.Add(address.ToString());
                }
            }
        }
        catch (SocketException)
        {
        }

        if (addresses.Count == 0)
        {
            addresses.Add("127.0.0.1");
        }

        return addresses;
    }

    private void Report(string message) => Status?.Invoke(message);

    private static string NewCode() => RandomNumberGenerator.GetInt32(0, 1000000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    private static string SourcePath(string archiveId, string id, string name) => $"link/{archiveId}/{id}/{Path.GetFileName(name)}";

    private static string SourcePath(string archiveId, ItemBody item) => SourcePath(archiveId, item.Id, item.Name);

    private static TcpListener Listen(LinkHostOptions options, string stateDir)
    {
        if (options.EphemeralCertificate || options.Port != 0)
        {
            var listener = new TcpListener(IPAddress.Any, options.Port);
            listener.Start();
            return listener;
        }

        string portFile = Path.Combine(stateDir, "port.txt");
        if (int.TryParse(File.Exists(portFile) ? File.ReadAllText(portFile).Trim() : "", out int saved) && saved is > 0 and < 65536)
        {
            try
            {
                var reused = new TcpListener(IPAddress.Any, saved);
                reused.Start();
                return reused;
            }
            catch (SocketException)
            {
            }
        }

        var fresh = new TcpListener(IPAddress.Any, 0);
        fresh.Start();
        Directory.CreateDirectory(stateDir);
        File.WriteAllText(portFile, ((IPEndPoint)fresh.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return fresh;
    }

    private static DateTimeOffset? FromUnix(long seconds) =>
        seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return LinkBytes.Hex(SHA256.HashData(stream));
    }

    private static X509Certificate2 LoadCertificate(bool ephemeral, string stateDir)
    {
        string stored = Path.Combine(stateDir, "host.pfx");
        if (!ephemeral && File.Exists(stored))
        {
            try
            {
                byte[] protectedBytes = File.ReadAllBytes(stored);
                byte[] pfx = PlatformServices.DataProtector.Unprotect(protectedBytes);
                return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
            }
            catch (CryptographicException)
            {
            }
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=PicHarbor Link", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        byte[] exported = created.Export(X509ContentType.Pfx);
        if (!ephemeral)
        {
            Directory.CreateDirectory(stateDir);
            byte[] storedBytes = PlatformServices.DataProtector.Protect(exported);
            File.WriteAllBytes(stored, storedBytes);
        }

        return X509CertificateLoader.LoadPkcs12(exported, null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
    }

    private void SaveDevices()
    {
        if (!persistState)
        {
            return;
        }

        Directory.CreateDirectory(stateDirectory);
        byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(devices.Values.ToList(), LinkJson.Options));
        byte[] stored = PlatformServices.DataProtector.Protect(json);
        File.WriteAllBytes(Path.Combine(stateDirectory, "devices.bin"), stored);
    }

    private static List<PairedDevice> LoadDevices(string stateDir)
    {
        string path = Path.Combine(stateDir, "devices.bin");
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            byte[] stored = File.ReadAllBytes(path);
            byte[] json = PlatformServices.DataProtector.Unprotect(stored);
            return JsonSerializer.Deserialize<List<PairedDevice>>(json, LinkJson.Options) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return [];
        }
    }

    private void TryPromoteOrMergeIdentityInArchive(string platform, string model, string displayName, string archiveId, string? migratedFromArchiveId)
    {
        string root = options.ArchiveRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        string? detCode = LinkDesk.TryExtractDeterministicCode(archiveId);
        if (detCode is null)
        {
            return;
        }

        try
        {
            string normPlatform = string.Equals(platform, "ios", StringComparison.OrdinalIgnoreCase) ? "iphone" : platform.ToLowerInvariant();
            string normModel = DeviceCodeIdentity.NormalizeModelCode(model);
            string tempBucket = DeviceCodeIdentity.BuildTemporaryBucketId(platform, normModel);
            string? legacyUdid = null;
            string? legacyPh = null;
            if (!string.IsNullOrWhiteSpace(migratedFromArchiveId) && !DeviceCodeIdentity.IsTemporaryDeviceId(migratedFromArchiveId))
            {
                legacyUdid = migratedFromArchiveId;
                string stripped = migratedFromArchiveId.StartsWith("android:", StringComparison.OrdinalIgnoreCase)
                    ? migratedFromArchiveId["android:".Length..]
                    : migratedFromArchiveId;
                if (DeviceCodeIdentity.IsLegacyPhCode(stripped))
                {
                    legacyPh = stripped;
                }
            }

            var derivation = new DeviceCodeDerivation(detCode, string.Empty, normModel);
            DeviceIdentityService.BindOrPromoteDevice(
                archiveRoot: root,
                platform: normPlatform,
                model: normModel,
                derivation: derivation,
                confirmNewOnSameModel: true,
                legacyUdid: legacyUdid,
                legacyPhCode: legacyPh,
                tempUdid: tempBucket,
                displayName: displayName);
        }
        catch (Exception ex)
        {
            Report($"设备身份合并提示：{ex.Message}");
        }
    }

    private async Task TransferWatchdogLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
            {
                string? stalePairingId = null;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                lock (transferSync)
                {
                    if (activeTransfer is not null
                        && activeTransfer.State is LinkTransferState.Running or LinkTransferState.Resuming
                        && lastTransferActivityAt != DateTimeOffset.MinValue
                        && now - lastTransferActivityAt >= transferIdleTimeout)
                    {
                        stalePairingId = activeTransfer.PairingId;
                    }
                }

                if (stalePairingId is not null)
                {
                    MarkTransferInterrupted(stalePairingId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task StagingCleanupLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
            {
                CleanupStaleStagingFiles();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private string ActiveTransferStateFilePath => Path.Combine(stateDirectory, "active-transfer.json");

    private void PersistActiveTransferLocked()
    {
        if (!persistState || activeTransfer is null) return;
        LinkOffer? offer = desk.ActiveAcceptedOffer(activeTransfer.PairingId);
        if (offer is null || !offer.Accepted) return;

        try
        {
            Directory.CreateDirectory(stateDirectory);
            ArchiveTarget target = TargetFor(activeTransfer.PairingId);
            var payload = new PersistedTransferState(
                Version: 1,
                Offer: offer,
                Target: target,
                Snapshot: new PersistedTransferSnapshot(
                    TransferId: activeTransfer.TransferId,
                    PairingId: activeTransfer.PairingId,
                    PeerName: activeTransfer.PeerName,
                    Platform: activeTransfer.Platform,
                    Direction: activeTransfer.Direction,
                    IsTemporary: activeTransfer.IsTemporary,
                    PlannedCount: activeTransfer.PlannedCount,
                    CopiedCount: activeTransfer.CopiedCount,
                    SkippedCount: activeTransfer.SkippedCount,
                    FailedCount: activeTransfer.FailedCount,
                    TotalBytes: activeTransfer.TotalBytes,
                    BytesTransferred: activeTransfer.BytesTransferred,
                    StartedAt: activeTransfer.StartedAt,
                    CurrentItem: activeTransfer.CurrentItem),
                UpdatedAt: DateTimeOffset.UtcNow);
            string json = JsonSerializer.Serialize(payload, LinkJson.Options);
            string tmp = ActiveTransferStateFilePath + ".tmp";
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, ActiveTransferStateFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void ClearPersistedTransferLocked()
    {
        if (!persistState) return;
        try
        {
            if (File.Exists(ActiveTransferStateFilePath))
            {
                File.Delete(ActiveTransferStateFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void RestorePersistedTransfer()
    {
        if (!persistState || !File.Exists(ActiveTransferStateFilePath)) return;
        try
        {
            string json = File.ReadAllText(ActiveTransferStateFilePath, Encoding.UTF8);
            var persisted = JsonSerializer.Deserialize<PersistedTransferState>(json, LinkJson.Options);
            if (persisted?.Offer is null || !persisted.Offer.Accepted || persisted.Snapshot is null || string.IsNullOrWhiteSpace(persisted.Offer.PairingId))
            {
                return;
            }

            desk.RestoreAcceptedOffer(persisted.Offer);
            if (persisted.Target is not null && !string.IsNullOrWhiteSpace(persisted.Target.Root))
            {
                transferTargets[persisted.Offer.PairingId] = persisted.Target;
            }

            var s = persisted.Snapshot;
            lock (transferSync)
            {
                priorRunCopied = Math.Max(0, s.CopiedCount);
                activeTransfer = new LinkTransferSnapshot(
                    TransferId: string.IsNullOrWhiteSpace(s.TransferId) ? $"wireless-{Guid.NewGuid():N}" : s.TransferId,
                    PairingId: s.PairingId,
                    PeerName: string.IsNullOrWhiteSpace(s.PeerName) ? "Phone" : s.PeerName,
                    Platform: string.IsNullOrWhiteSpace(s.Platform) ? "wireless" : s.Platform,
                    Direction: string.IsNullOrWhiteSpace(s.Direction) ? persisted.Offer.Direction : s.Direction,
                    IsTemporary: s.IsTemporary,
                    IsRunning: false,
                    IsCompleted: false,
                    IsFailed: false,
                    PlannedCount: Math.Max(0, s.PlannedCount),
                    CopiedCount: Math.Max(0, s.CopiedCount),
                    SkippedCount: Math.Max(0, s.SkippedCount),
                    FailedCount: Math.Max(0, s.FailedCount),
                    TotalBytes: Math.Max(0, s.TotalBytes),
                    BytesTransferred: Math.Max(0, s.BytesTransferred),
                    SpeedBytesPerSecond: 0,
                    CurrentItem: s.CurrentItem,
                    ErrorMessage: null,
                    StartedAt: s.StartedAt,
                    FinishedAt: null,
                    State: LinkTransferState.Interrupted);
                lastTransferActivityAt = DateTimeOffset.MinValue;
            }
            transferStates[persisted.Offer.PairingId] = "已恢复中断的传输，手机重连后将自动续传。";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
    }

    private void StartTransferTracking(string pairingId, string direction, int count, bool isTemporary)
    {
        LinkTransferSnapshot snap;
        lock (transferSync)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            lastTransferActivityAt = now;
            if (activeTransfer is not null
                && activeTransfer.PairingId == pairingId
                && activeTransfer.State == LinkTransferState.Interrupted)
            {
                priorRunCopied = activeTransfer.CopiedCount;
                lastSpeedSampleAt = now;
                lastSpeedSampleBytes = activeTransfer.BytesTransferred;
                snap = activeTransfer with
                {
                    IsRunning = true,
                    IsCompleted = false,
                    IsFailed = false,
                    PlannedCount = Math.Max(activeTransfer.PlannedCount, Math.Max(0, count)),
                    SpeedBytesPerSecond = 0,
                    ErrorMessage = null,
                    FinishedAt = null,
                    State = LinkTransferState.Resuming,
                };
                activeTransfer = snap;
            }
            else
            {
                string peerName = OnlinePeers.FirstOrDefault(p => p.PairingId == pairingId)?.Name
                    ?? devices.GetValueOrDefault(pairingId)?.Name
                    ?? "Phone";
                string platform = OnlinePeers.FirstOrDefault(p => p.PairingId == pairingId)?.Platform
                    ?? devices.GetValueOrDefault(pairingId)?.Platform
                    ?? "wireless";
                priorRunCopied = 0;
                lastSpeedSampleAt = now;
                lastSpeedSampleBytes = 0;
                snap = new LinkTransferSnapshot(
                    TransferId: $"wireless-{Guid.NewGuid():N}",
                    PairingId: pairingId,
                    PeerName: peerName,
                    Platform: platform,
                    Direction: direction,
                    IsTemporary: isTemporary,
                    IsRunning: true,
                    IsCompleted: false,
                    IsFailed: false,
                    PlannedCount: Math.Max(0, count),
                    CopiedCount: 0,
                    SkippedCount: 0,
                    FailedCount: 0,
                    TotalBytes: 0,
                    BytesTransferred: 0,
                    SpeedBytesPerSecond: 0,
                    CurrentItem: null,
                    ErrorMessage: null,
                    StartedAt: now,
                    FinishedAt: null,
                    State: LinkTransferState.Running);
                activeTransfer = snap;
            }
            PersistActiveTransferLocked();
        }
        TransferProgressChanged?.Invoke(snap);
    }

    private void UpdateTransferManifest(string pairingId, int totalCount, int skippedCount, long needBytes)
    {
        LinkTransferSnapshot? snap = null;
        lock (transferSync)
        {
            if (activeTransfer is null || activeTransfer.PairingId != pairingId) return;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            lastTransferActivityAt = now;

            LinkTransferState nextState = activeTransfer.State == LinkTransferState.Interrupted
                ? LinkTransferState.Resuming
                : activeTransfer.State;
            if (activeTransfer.State == LinkTransferState.Interrupted)
            {
                priorRunCopied = activeTransfer.CopiedCount;
                lastSpeedSampleAt = now;
                lastSpeedSampleBytes = activeTransfer.BytesTransferred;
            }

            int nextPlanned = Math.Max(activeTransfer.PlannedCount, Math.Max(0, totalCount));
            int prevSkipped = activeTransfer.SkippedCount;
            int nextSkipped = Math.Max(prevSkipped, Math.Max(0, skippedCount));
            int deltaSkipped = Math.Max(0, nextSkipped - prevSkipped);
            int absorbed = Math.Min(priorRunCopied, deltaSkipped);
            priorRunCopied -= absorbed;
            int nextCopied = Math.Max(0, activeTransfer.CopiedCount - absorbed);

            snap = activeTransfer with
            {
                IsRunning = true,
                IsCompleted = false,
                IsFailed = false,
                FinishedAt = null,
                PlannedCount = nextPlanned,
                CopiedCount = nextCopied,
                SkippedCount = nextSkipped,
                TotalBytes = Math.Max(activeTransfer.TotalBytes, activeTransfer.BytesTransferred + Math.Max(0, needBytes)),
                State = nextState,
            };
            activeTransfer = snap;
            PersistActiveTransferLocked();
        }
        if (snap is not null) TransferProgressChanged?.Invoke(snap);
    }

    private void RecordTransferChunk(string pairingId, string currentItem, long chunkBytes)
    {
        LinkTransferSnapshot? snap = null;
        lock (transferSync)
        {
            if (activeTransfer is null || activeTransfer.PairingId != pairingId) return;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            lastTransferActivityAt = now;
            LinkTransferState nextState = activeTransfer.State == LinkTransferState.Interrupted
                ? LinkTransferState.Resuming
                : activeTransfer.State;
            long nextBytes = activeTransfer.BytesTransferred + Math.Max(0, chunkBytes);
            double speed = activeTransfer.SpeedBytesPerSecond;
            double dt = (now - lastSpeedSampleAt).TotalSeconds;
            if (dt >= 0.4)
            {
                double inst = (nextBytes - lastSpeedSampleBytes) / dt;
                speed = speed <= 0 ? inst : (speed * 0.6 + inst * 0.4);
                lastSpeedSampleAt = now;
                lastSpeedSampleBytes = nextBytes;
            }
            snap = activeTransfer with
            {
                IsRunning = true,
                IsCompleted = false,
                IsFailed = false,
                BytesTransferred = nextBytes,
                SpeedBytesPerSecond = speed,
                CurrentItem = currentItem,
                State = nextState,
            };
            activeTransfer = snap;
        }
        if (snap is not null) TransferProgressChanged?.Invoke(snap);
    }

    private void RecordTransferFileOutcome(string pairingId, bool copied, bool failed, string currentItem)
    {
        LinkTransferSnapshot? snap = null;
        lock (transferSync)
        {
            if (activeTransfer is null || activeTransfer.PairingId != pairingId) return;
            lastTransferActivityAt = DateTimeOffset.UtcNow;
            snap = activeTransfer with
            {
                CopiedCount = activeTransfer.CopiedCount + (copied ? 1 : 0),
                FailedCount = activeTransfer.FailedCount + (failed ? 1 : 0),
                CurrentItem = currentItem,
            };
            activeTransfer = snap;
            PersistActiveTransferLocked();
        }
        if (snap is not null) TransferProgressChanged?.Invoke(snap);
    }

    private void FinishTransferTracking(string pairingId, LinkTransferState terminalState, string? errorMessage)
    {
        LinkTransferSnapshot? snap = null;
        lock (transferSync)
        {
            if (activeTransfer is null || activeTransfer.PairingId != pairingId) return;
            priorRunCopied = 0;
            snap = activeTransfer with
            {
                IsRunning = false,
                IsCompleted = terminalState == LinkTransferState.Completed,
                IsFailed = terminalState == LinkTransferState.Failed,
                SpeedBytesPerSecond = 0,
                ErrorMessage = errorMessage,
                FinishedAt = DateTimeOffset.UtcNow,
                State = terminalState,
            };
            activeTransfer = snap;
            ClearPersistedTransferLocked();
        }
        if (snap is not null) TransferProgressChanged?.Invoke(snap);
    }

    private sealed record PersistedTransferState(
        int Version,
        LinkOffer Offer,
        ArchiveTarget? Target,
        PersistedTransferSnapshot Snapshot,
        DateTimeOffset UpdatedAt);

    private sealed record PersistedTransferSnapshot(
        string TransferId,
        string PairingId,
        string PeerName,
        string Platform,
        string Direction,
        bool IsTemporary,
        int PlannedCount,
        int CopiedCount,
        int SkippedCount,
        int FailedCount,
        long TotalBytes,
        long BytesTransferred,
        DateTimeOffset StartedAt,
        string? CurrentItem);

    private sealed record PairedDevice(string Id, string Name, string Platform, string PublicKey, string? ArchiveId = null);

    private sealed record HelloBody(string? ArchiveId, string? Name, string? Platform, bool Directory, bool Unreadable, string[]? Capabilities = null, string? Model = null);

    private sealed record FinishBody(bool Success, string? Error);

    private sealed record OfferBody(string? Direction, string? Scope, int Count);

    private sealed class SessionRun : IDisposable
    {
        public SessionRun(long sessionId, string root, string archiveId, OrganizeScheme scheme, TransferJournal journal, HashSet<string> usedDestPaths)
        {
            SessionId = sessionId;
            Root = root;
            ArchiveId = archiveId;
            Scheme = scheme;
            Journal = journal;
            UsedDestPaths = usedDestPaths;
        }

        public long SessionId { get; }
        public string Root { get; }
        public string ArchiveId { get; }
        public OrganizeScheme Scheme { get; }
        public TransferJournal Journal { get; }
        public HashSet<string> UsedDestPaths { get; }
        public object Gate { get; } = new();
        public int Files { get; set; }
        public long Bytes { get; set; }
        public void Dispose() => Journal.Dispose();
    }

    private sealed record ArchiveTarget(string Root, OrganizeScheme Scheme, bool GroupByDevice);

    private sealed record PairBody(string DeviceId, string? DeviceName, string? Platform, string? Nonce, string? Mac, string? PublicKey);

    private sealed record SessionBody(string? DeviceId, string? Nonce, string? Signature);

    private sealed record ManifestBody(string? Model, List<ItemBody>? Items);

    private sealed record ItemBody(string Id, string Name, long Size, long Created, string? Sha256, string? PairId, string? Role);
}
