using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Util;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public interface IIPhoneDeviceProber
{
    Task<DeviceProbeResult> ProbeAsync(CancellationToken cancellationToken = default);
}

public sealed class CoreIPhoneDeviceProber : IIPhoneDeviceProber
{
    public Task<DeviceProbeResult> ProbeAsync(CancellationToken cancellationToken = default) =>
        DeviceDetector.ProbeAsync(TimeSpan.FromSeconds(1.5), cancellationToken);
}

public sealed record DiscoveredAndroidFtpDevice(string Host, int Port, string? Banner);

public interface IAndroidLanDiscoverer
{
    Task<IReadOnlyList<DiscoveredAndroidFtpDevice>> DiscoverAsync(int port, CancellationToken cancellationToken = default);
}

public sealed class LanAndroidFtpDiscoverer : IAndroidLanDiscoverer
{
    private const int MaxConcurrency = 64;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(350);

    public async Task<IReadOnlyList<DiscoveredAndroidFtpDevice>> DiscoverAsync(int port, CancellationToken cancellationToken = default)
    {
        List<string> candidates = EnumerateLocalSubnetHosts();
        if (candidates.Count == 0)
        {
            return [];
        }

        var discovered = new ConcurrentBag<DiscoveredAndroidFtpDevice>();
        using var gate = new SemaphoreSlim(MaxConcurrency, MaxConcurrency);

        var tasks = candidates.Select(async ip =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DiscoveredAndroidFtpDevice? hit = await ProbeHostAsync(ip, port, cancellationToken).ConfigureAwait(false);
                if (hit is not null)
                {
                    discovered.Add(hit);
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return discovered.OrderBy(d => d.Host, StringComparer.Ordinal).ToList();
    }

    private static async Task<DiscoveredAndroidFtpDevice?> ProbeHostAsync(string host, int port, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ConnectTimeout);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);

            using NetworkStream stream = client.GetStream();
            byte[] buf = new byte[256];
            int read = await stream.ReadAsync(buf, timeoutCts.Token).ConfigureAwait(false);
            if (read <= 0)
            {
                return null;
            }

            string banner = Encoding.ASCII.GetString(buf, 0, read).Trim();
            if (!banner.StartsWith("220", StringComparison.Ordinal))
            {
                return null;
            }

            return new DiscoveredAndroidFtpDevice(host, port, banner);
        }
        catch
        {
            return null;
        }
    }

    private static List<string> EnumerateLocalSubnetHosts()
    {
        var hosts = new List<string>();
        var seenSubnets = new HashSet<string>(StringComparer.Ordinal);

        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            IPInterfaceProperties props;
            try
            {
                props = ni.GetIPProperties();
            }
            catch
            {
                continue;
            }

            foreach (UnicastIPAddressInformation addr in props.UnicastAddresses)
            {
                if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                byte[] bytes = addr.Address.GetAddressBytes();
                if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                {
                    continue;
                }

                string prefix = $"{bytes[0]}.{bytes[1]}.{bytes[2]}";
                if (!seenSubnets.Add(prefix))
                {
                    continue;
                }

                for (int i = 1; i <= 254; i++)
                {
                    if (i == bytes[3])
                    {
                        continue;
                    }

                    hosts.Add($"{prefix}.{i}");
                }
            }
        }

        return hosts;
    }
}

public static class DeviceEndpoints
{
    public sealed record DiscoverAndroidRequest(int Port = 2121);

    public sealed record ListAndroidAlbumsRequest(
        string Host = "",
        int Port = 2121,
        string? Username = null,
        string? Password = null,
        bool IncludePhotos = true,
        bool IncludeVideos = true,
        bool IncludeScreenshots = true,
        bool IncludeHeic = true);

    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/devices/iphone", async (
            IIPhoneDeviceProber prober,
            LibraryRootRegistry registry,
            CancellationToken cancellationToken) =>
        {
            DeviceProbeResult probe = await prober.ProbeAsync(cancellationToken).ConfigureAwait(false);
            string statusCode = probe.Status switch
            {
                DeviceProbeStatus.Connected => "connected",
                DeviceProbeStatus.TrustRequired => "trust_required",
                DeviceProbeStatus.DriverServiceUnavailable => "driver_unavailable",
                _ => "not_connected"
            };

            string? derivedDeviceCode = null;
            if (probe.Status == DeviceProbeStatus.Connected && probe.Device is { } connectedDevice && !string.IsNullOrWhiteSpace(connectedDevice.SerialNumber))
            {
                LibraryRoot? primary = registry.All.FirstOrDefault(r => r.IsPrimary && !r.IsInaccessible)
                    ?? registry.All.FirstOrDefault(r => !r.IsInaccessible);
                if (primary is not null)
                {
                    DeviceBindResult? inherited = DeviceIdentityService.TryInheritConnectedIPhone(
                        primary.RootPath,
                        connectedDevice.Udid,
                        connectedDevice.SerialNumber,
                        connectedDevice.ProductType,
                        connectedDevice.Name);
                    derivedDeviceCode = inherited?.DeviceCode;
                }
            }

            return Results.Ok(new
            {
                connected = probe.Status == DeviceProbeStatus.Connected && probe.Device is not null,
                deviceName = probe.Device?.Name,
                udid = probe.Device?.Udid,
                productType = probe.Device?.ProductType,
                deviceCode = derivedDeviceCode,
                statusCode,
                message = probe.Message
            });
        });

        endpoints.MapPost("/api/android/discover", async (
            DiscoverAndroidRequest? request,
            IAndroidLanDiscoverer discoverer,
            CancellationToken cancellationToken) =>
        {
            int port = request?.Port is >= 1 and <= 65535 ? request.Port : 2121;
            IReadOnlyList<DiscoveredAndroidFtpDevice> devices = await discoverer
                .DiscoverAsync(port, cancellationToken)
                .ConfigureAwait(false);

            return Results.Ok(new
            {
                port,
                devices = devices.Select(d => new
                {
                    host = d.Host,
                    port = d.Port,
                    banner = d.Banner
                })
            });
        });

        endpoints.MapPost("/api/android/albums", async (
            ListAndroidAlbumsRequest? request,
            AndroidBackupOrchestrator orchestrator,
            ServerSettingsStore settingsStore,
            CancellationToken cancellationToken) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Host) || request.Port is < 1 or > 65535)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A valid FTP host and port (1-65535) are required.");
            }

            ServerPreferences prefs = settingsStore.Snapshot().Preferences ?? new ServerPreferences();
            string trimmedHost = request.Host.Trim();
            string effectiveUser = request.Username ?? prefs.AndroidFtpUser;
            string effectivePassword = !string.IsNullOrEmpty(request.Password)
                ? request.Password
                : (string.Equals(trimmedHost, prefs.AndroidFtpHost, StringComparison.OrdinalIgnoreCase)
                    ? settingsStore.GetAndroidFtpPassword()
                    : "");

            var endpoint = new AndroidFtpEndpoint(trimmedHost, request.Port, effectiveUser, effectivePassword);
            var filterOptions = new AndroidBackupFilterOptions
            {
                IncludePhotos = request.IncludePhotos,
                IncludeVideos = request.IncludeVideos,
                IncludeScreenshots = request.IncludeScreenshots,
                IncludeHeic = request.IncludeHeic
            };

            AndroidAlbumScanResult result = await orchestrator
                .ScanAlbumsAsync(endpoint, filterOptions, cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded)
            {
                return ApiError.Result(
                    StatusCodes.Status502BadGateway,
                    "ANDROID_FTP_ERROR",
                    result.ErrorMessage ?? "Failed to connect or enumerate albums over FTP.");
            }

            return Results.Ok(new
            {
                host = trimmedHost,
                port = request.Port,
                albums = result.DiscoveredAlbums.Select(a => new
                {
                    displayName = a.DisplayName,
                    remotePath = a.RemotePath,
                    fileCount = a.FileCount,
                    totalBytes = a.TotalBytes,
                    totalSizeText = ByteSize.Humanize(a.TotalBytes),
                    isDefaultSelected = a.IsDefaultSelected,
                    category = a.Category
                })
            });
        });

        return endpoints;
    }
}
