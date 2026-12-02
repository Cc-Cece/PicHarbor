using System.Text;
using PicHarbor.Core.Device;
using PicHarbor.Core.Link;
using PicHarbor.Core.Organize;
using PicHarbor.Server.Storage;
using QRCoder;

namespace PicHarbor.Server.Endpoints;

public sealed record WirelessOfferActionRequest(string? PairingId = null);

public sealed record WirelessPeerDto(
    string PairingId,
    string Name,
    string Platform,
    string? ArchiveId,
    bool Online,
    bool Ready,
    string? TransferStatus);

public sealed record WirelessOfferDto(
    string Id,
    string PairingId,
    string Direction,
    string Scope,
    int Count,
    DateTimeOffset Expires,
    bool Accepted);

public sealed record WirelessStatusSnapshot(
    bool Running,
    int Port,
    string? Code,
    string? QrText,
    string? QrSvgDataUri,
    IReadOnlyList<string> Addresses,
    string? Fingerprint,
    string? StatusText,
    IReadOnlyList<WirelessPeerDto> Peers,
    IReadOnlyList<WirelessOfferDto> Offers,
    IReadOnlyList<string> RecentLogs);

public sealed class ServerWirelessLinkService : IAsyncDisposable
{
    private readonly LibraryRootRegistry libraryRegistry;
    private readonly ServerSettingsStore settingsStore;
    private readonly object sync = new();
    private readonly Queue<string> recentLogs = new();

    private LinkHost? host;
    private string? lastStatus;

    public ServerWirelessLinkService(LibraryRootRegistry libraryRegistry, ServerSettingsStore settingsStore)
    {
        this.libraryRegistry = libraryRegistry;
        this.settingsStore = settingsStore;
    }

    public WirelessStatusSnapshot GetStatus()
    {
        lock (sync)
        {
            return BuildSnapshotLocked();
        }
    }

    public WirelessStatusSnapshot Start()
    {
        libraryRegistry.Refresh();
        LibraryRoot? primary = libraryRegistry.GetPrimaryRoot();
        ServerPreferences prefs = settingsStore.Snapshot().Preferences ?? new ServerPreferences();
        OrganizeScheme scheme = OrganizeSchemes.TryParse(prefs.OrganizeScheme) ?? OrganizeSchemes.Default;

        lock (sync)
        {
            if (host is not null)
            {
                host.UseArchive(primary?.RootPath ?? "", scheme, prefs.GroupMediaByDevice);
                return BuildSnapshotLocked();
            }

            var options = new LinkHostOptions
            {
                ArchiveRoot = primary?.RootPath ?? "",
                Scheme = scheme,
                GroupByDevice = prefs.GroupMediaByDevice,
                Port = 0,
                Beacon = true
            };

            LinkHost started = LinkHost.Start(options);
            started.Status += msg =>
            {
                lock (sync)
                {
                    lastStatus = msg;
                    AppendLogLocked(msg);
                }
            };
            started.OfferArrived += offer =>
            {
                lock (sync)
                {
                    AppendLogLocked($"Incoming wireless offer ({offer.Count} files) from {offer.PairingId[..Math.Min(8, offer.PairingId.Length)]}");
                }
            };
            host = started;
            lastStatus = null;
            return BuildSnapshotLocked();
        }
    }

    public void SyncArchiveFromSettings()
    {
        libraryRegistry.Refresh();
        LibraryRoot? primary = libraryRegistry.GetPrimaryRoot();
        ServerPreferences prefs = settingsStore.Snapshot().Preferences ?? new ServerPreferences();
        OrganizeScheme scheme = OrganizeSchemes.TryParse(prefs.OrganizeScheme) ?? OrganizeSchemes.Default;
        lock (sync)
        {
            host?.UseArchive(primary?.RootPath ?? "", scheme, prefs.GroupMediaByDevice);
        }
    }

    private void AppendLogLocked(string? msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return;
        recentLogs.Enqueue($"[{DateTimeOffset.Now:HH:mm:ss}] {msg.Trim()}");
        while (recentLogs.Count > 100)
        {
            recentLogs.Dequeue();
        }
    }

    public async Task<WirelessStatusSnapshot> StopAsync()
    {
        LinkHost? toStop;
        lock (sync)
        {
            toStop = host;
            host = null;
            lastStatus = null;
        }

        if (toStop is not null)
        {
            await toStop.DisposeAsync().ConfigureAwait(false);
        }

        return GetStatus();
    }

    public string? NoteIphoneUdid(string udid)
    {
        lock (sync)
        {
            host?.NoteIphoneUdid(udid);
            return host is null ? null : udid;
        }
    }

    public WirelessStatusSnapshot RefreshCode()
    {
        lock (sync)
        {
            host?.RefreshPairingCode();
            return BuildSnapshotLocked();
        }
    }

    public bool AcceptOffer(string offerId, string pairingId)
    {
        lock (sync)
        {
            return host is not null && host.AcceptOffer(offerId, pairingId);
        }
    }

    public bool RejectOffer(string offerId, string pairingId)
    {
        lock (sync)
        {
            if (host is null)
            {
                return false;
            }

            host.RejectOffer(offerId, pairingId);
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private WirelessStatusSnapshot BuildSnapshotLocked()
    {
        if (host is null)
        {
            return new WirelessStatusSnapshot(
                Running: false,
                Port: 0,
                Code: null,
                QrText: null,
                QrSvgDataUri: null,
                Addresses: [],
                Fingerprint: null,
                StatusText: null,
                Peers: [],
                Offers: [],
                RecentLogs: recentLogs.ToList());
        }

        string qrText = host.QrText;
        string? qrSvgDataUri = RenderQrSvgDataUri(qrText);
        List<WirelessPeerDto> peers = host.KnownPeers
            .Select(p => new WirelessPeerDto(
                p.PairingId,
                p.Name,
                p.Platform,
                p.ArchiveId,
                p.Online,
                p.Ready,
                host.TransferStatus(p.PairingId)))
            .ToList();

        List<WirelessOfferDto> offers = host.OpenOffers
            .Select(o => new WirelessOfferDto(
                o.Id,
                o.PairingId,
                o.Direction,
                o.Scope,
                o.Count,
                o.Expires,
                o.Accepted))
            .ToList();

        return new WirelessStatusSnapshot(
            Running: true,
            Port: host.Port,
            Code: host.Code,
            QrText: qrText,
            QrSvgDataUri: qrSvgDataUri,
            Addresses: host.Addresses.ToList(),
            Fingerprint: host.Fingerprint,
            StatusText: lastStatus,
            Peers: peers,
            Offers: offers,
            RecentLogs: recentLogs.ToList());
    }

    internal static string? RenderQrSvgDataUri(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
        int size = data.ModuleMatrix.Count;
        var sb = new StringBuilder(size * size * 16);
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {size} {size}\" shape-rendering=\"crispEdges\">");
        sb.Append("<rect width=\"100%\" height=\"100%\" fill=\"#ffffff\"/>");
        sb.Append("<path fill=\"#111111\" d=\"");
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (data.ModuleMatrix[y][x])
                {
                    sb.Append($"M{x},{y}h1v1h-1z");
                }
            }
        }

        sb.Append("\"/></svg>");
        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()));
        return $"data:image/svg+xml;base64,{base64}";
    }
}

public static class WirelessEndpoints
{
    public static IEndpointRouteBuilder MapWirelessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/wireless/status", (ServerWirelessLinkService wireless) =>
            Results.Ok(wireless.GetStatus()));

        endpoints.MapPost("/api/wireless/start", (ServerWirelessLinkService wireless) =>
        {
            try
            {
                return Results.Ok(wireless.Start());
            }
            catch (Exception ex)
            {
                return ApiError.Result(StatusCodes.Status500InternalServerError, "WIRELESS_START_FAILED", ex.Message);
            }
        });

        endpoints.MapPost("/api/wireless/stop", async (ServerWirelessLinkService wireless) =>
            Results.Ok(await wireless.StopAsync().ConfigureAwait(false)));

        endpoints.MapPost("/api/wireless/refresh-code", (ServerWirelessLinkService wireless) =>
            Results.Ok(wireless.RefreshCode()));

        endpoints.MapPost("/api/wireless/write-iphone-identity", async (
            IIPhoneDeviceProber prober,
            ServerWirelessLinkService wireless,
            CancellationToken ct) =>
        {
            DeviceProbeResult probe = await prober.ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Status != DeviceProbeStatus.Connected || probe.Device is null || string.IsNullOrWhiteSpace(probe.Device.Udid))
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "IPHONE_NOT_CONNECTED", "Connect an unlocked iPhone via USB first.");
            }

            if (!wireless.GetStatus().Running)
            {
                wireless.Start();
            }

            wireless.NoteIphoneUdid(probe.Device.Udid);
            return Results.Ok(new
            {
                written = true,
                udid = probe.Device.Udid,
                deviceName = probe.Device.Name
            });
        });

        endpoints.MapPost("/api/wireless/offers/{offerId}/accept", (
            string offerId,
            WirelessOfferActionRequest? body,
            ServerWirelessLinkService wireless) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.PairingId))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "pairingId is required.");
            }

            bool accepted = wireless.AcceptOffer(offerId, body.PairingId.Trim());
            return accepted
                ? Results.Ok(wireless.GetStatus())
                : ApiError.Result(StatusCodes.Status404NotFound, "OFFER_NOT_FOUND", "Wireless offer not found or expired.");
        });

        endpoints.MapPost("/api/wireless/offers/{offerId}/reject", (
            string offerId,
            WirelessOfferActionRequest? body,
            ServerWirelessLinkService wireless) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.PairingId))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "pairingId is required.");
            }

            wireless.RejectOffer(offerId, body.PairingId.Trim());
            return Results.Ok(wireless.GetStatus());
        });

        return endpoints;
    }
}
