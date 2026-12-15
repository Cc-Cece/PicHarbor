using System.Text;
using System.Text.Json;
using PicHarbor.Core.Device;
using PicHarbor.Core.Link;
using PicHarbor.Core.Organize;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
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
    string? TransferStatus,
    bool IsTemporary = false,
    string? DeviceCode = null,
    string IdentityStatus = "pending");

public sealed record WirelessOfferDto(
    string Id,
    string PairingId,
    string Direction,
    string Scope,
    int Count,
    DateTimeOffset Expires,
    bool Accepted,
    bool IsTemporary = false);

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
    private readonly ServerTaskManager? taskManager;
    private readonly object sync = new();
    private readonly Queue<string> recentLogs = new();
    private readonly Dictionary<string, LinkScopeSpec> savedScopes;

    private LinkHost? host;
    private string? lastStatus;

    private static string ScopeFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PicHarbor", "link", "scopes.json");

    public ServerWirelessLinkService(
        LibraryRootRegistry libraryRegistry,
        ServerSettingsStore settingsStore,
        ServerTaskManager? taskManager = null)
    {
        this.libraryRegistry = libraryRegistry;
        this.settingsStore = settingsStore;
        this.taskManager = taskManager;
        savedScopes = LoadScopes();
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
            started.TransferProgressChanged += snap => PublishTransferTask(snap);
            if (started.ActiveTransfer is { } restored)
            {
                PublishTransferTask(restored);
            }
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

    public object GetScopeAndCatalog(string pairingId)
    {
        lock (sync)
        {
            string key = ResolveScopeKeyLocked(pairingId);
            LinkScopeSpec spec = savedScopes.GetValueOrDefault(key) ?? new LinkScopeSpec();
            LinkCatalogReport? report = host?.Catalog(pairingId);
            return BuildScopeResponse(pairingId, spec, report);
        }
    }

    public (bool Ok, string? Error, object? Payload) SaveScopeAndRequestCatalog(string pairingId, LinkScopeSpec spec)
    {
        string? err = spec.Validate();
        if (err is not null)
        {
            return (false, err, null);
        }

        lock (sync)
        {
            string key = ResolveScopeKeyLocked(pairingId);
            savedScopes[key] = spec;
            SaveScopesLocked();
            if (host is not null && !string.IsNullOrWhiteSpace(pairingId) && pairingId != "default")
            {
                try
                {
                    host.RequestCatalog(pairingId, spec);
                }
                catch
                {
                    // Peer may be offline or not scopeV2; scope is still persisted.
                }
            }
            LinkCatalogReport? report = host?.Catalog(pairingId);
            return (true, null, BuildScopeResponse(pairingId, spec, report));
        }
    }

    public (bool Ok, string? Error) AskPeerBackup(string pairingId)
    {
        lock (sync)
        {
            if (host is null)
            {
                return (false, "Wireless listener is not running.");
            }

            string key = ResolveScopeKeyLocked(pairingId);
            LinkScopeSpec spec = savedScopes.GetValueOrDefault(key) ?? new LinkScopeSpec();
            string? err = spec.Validate();
            if (err is not null)
            {
                return (false, err);
            }

            LinkCatalogReport? report = host.Catalog(pairingId);
            int count = report?.Count ?? 0;
            string wireScope = spec.ToWire();
            LinkOffer? offer = host.AskPhone(pairingId, wireScope, count);
            if (offer is null)
            {
                // Fallback to legacy "all" scope if peer doesn't support scope2.
                offer = host.AskPhone(pairingId, "all", count);
            }

            if (offer is null)
            {
                return (false, "Could not send backup request to peer.");
            }

            AppendLogLocked($"Requested wireless backup from {pairingId[..Math.Min(8, pairingId.Length)]} ({spec.Mode})");
            return (true, null);
        }
    }

    private string ResolveScopeKeyLocked(string pairingId)
    {
        if (string.IsNullOrWhiteSpace(pairingId) || pairingId == "default") return "default";
        var peer = host?.KnownPeers.FirstOrDefault(p => string.Equals(p.PairingId, pairingId, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(peer?.ArchiveId) ? peer.ArchiveId! : pairingId;
    }

    private static object BuildScopeResponse(string pairingId, LinkScopeSpec spec, LinkCatalogReport? report) => new
    {
        pairingId,
        scope = new
        {
            mode = spec.Mode,
            albums = spec.Albums,
            dateEnabled = spec.DateEnabled,
            from = spec.From,
            to = spec.To,
            photos = spec.Photos,
            videos = spec.Videos,
            ignoreSmallImages = spec.IgnoreSmallImages,
            minImageKb = spec.MinImageKb,
            filterCache = spec.FilterCache
        },
        catalog = report is null ? null : new
        {
            count = report.Count,
            bytes = report.Bytes,
            unknownSize = report.UnknownSize,
            unknownDate = report.UnknownDate,
            timeZone = report.TimeZone,
            error = report.Error,
            albums = report.Albums.Select(a => new
            {
                id = a.Id,
                name = a.Name,
                count = a.Count,
                isDefault = a.IsDefault
            }).ToList()
        }
    };

    private static Dictionary<string, LinkScopeSpec> LoadScopes()
    {
        try
        {
            if (File.Exists(ScopeFilePath))
            {
                return JsonSerializer.Deserialize<Dictionary<string, LinkScopeSpec>>(File.ReadAllText(ScopeFilePath))
                    ?? new Dictionary<string, LinkScopeSpec>(StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
        }
        return new Dictionary<string, LinkScopeSpec>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveScopesLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(ScopeFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = ScopeFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(savedScopes), Encoding.UTF8);
            File.Move(tmp, ScopeFilePath, overwrite: true);
        }
        catch
        {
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
            .Select(p =>
            {
                bool isTemp = p.IsTemporary || string.IsNullOrWhiteSpace(p.ArchiveId);
                string idStatus = isTemp ? "temporary" : (!string.IsNullOrWhiteSpace(p.DeviceCode) ? "bound" : "bound");
                return new WirelessPeerDto(
                    p.PairingId,
                    p.Name,
                    p.Platform,
                    p.ArchiveId,
                    p.Online,
                    p.Ready,
                    host.TransferStatus(p.PairingId),
                    isTemp,
                    p.DeviceCode,
                    idStatus);
            })
            .ToList();

        List<WirelessOfferDto> offers = host.OpenOffers
            .Select(o => new WirelessOfferDto(
                o.Id,
                o.PairingId,
                o.Direction,
                o.Scope,
                o.Count,
                o.Expires,
                o.Accepted,
                o.IsTemporary))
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

    public bool RemovePairing(string pairingId)
    {
        lock (sync)
        {
            return host is not null && host.RemovePairing(pairingId);
        }
    }

    private void PublishTransferTask(LinkTransferSnapshot snap)
    {
        if (taskManager is null) return;
        ServerTaskState state = snap.State switch
        {
            LinkTransferState.Running or LinkTransferState.Resuming => ServerTaskState.Running,
            LinkTransferState.Interrupted => ServerTaskState.Interrupted,
            LinkTransferState.Completed => ServerTaskState.Completed,
            LinkTransferState.Stopped => ServerTaskState.Cancelled,
            LinkTransferState.Failed => ServerTaskState.Failed,
            _ => snap.IsRunning
                ? ServerTaskState.Running
                : snap.IsFailed
                    ? ServerTaskState.Failed
                    : ServerTaskState.Completed
        };
        string? phase = snap.State switch
        {
            LinkTransferState.Resuming => "resuming",
            LinkTransferState.Interrupted => "interrupted",
            _ => null
        };
        int completedCount = snap.CopiedCount + snap.SkippedCount + snap.FailedCount;
        string libraryId = libraryRegistry.PrimaryRootId ?? "";
        var status = new ServerTaskStatus(
            TaskId: snap.TransferId,
            Kind: ServerTaskKind.WirelessTransfer,
            State: state,
            LibraryId: libraryId,
            StartedAt: snap.StartedAt,
            FinishedAt: snap.FinishedAt,
            PlannedCount: Math.Max(snap.PlannedCount, completedCount),
            CompletedCount: completedCount,
            CopiedCount: snap.CopiedCount,
            SkippedCount: snap.SkippedCount,
            FailedCount: snap.FailedCount,
            TotalBytes: snap.TotalBytes,
            BytesTransferred: snap.BytesTransferred,
            CurrentItem: snap.CurrentItem ?? snap.PeerName,
            ErrorCode: snap.IsFailed ? "WIRELESS_TRANSFER_FAILED" : null,
            ErrorMessage: snap.ErrorMessage,
            SpeedBytesPerSecond: snap.SpeedBytesPerSecond,
            SupportsPause: false,
            Phase: phase);
        taskManager.UpsertExternalTask(status);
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

        endpoints.MapGet("/api/wireless/scope/{pairingId}", (string pairingId, ServerWirelessLinkService wireless) =>
            Results.Ok(wireless.GetScopeAndCatalog(pairingId)));

        endpoints.MapPut("/api/wireless/scope/{pairingId}", (
            string pairingId,
            LinkScopeSpec? body,
            ServerWirelessLinkService wireless) =>
        {
            LinkScopeSpec spec = body ?? new LinkScopeSpec();
            (bool ok, string? error, object? payload) = wireless.SaveScopeAndRequestCatalog(pairingId, spec);
            return ok
                ? Results.Ok(payload)
                : ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_SCOPE", error ?? "Invalid wireless scope.");
        });

        endpoints.MapPost("/api/wireless/ask/{pairingId}", (string pairingId, ServerWirelessLinkService wireless) =>
        {
            (bool ok, string? error) = wireless.AskPeerBackup(pairingId);
            return ok
                ? Results.Ok(wireless.GetStatus())
                : ApiError.Result(StatusCodes.Status409Conflict, "WIRELESS_ASK_FAILED", error ?? "Failed to request wireless backup.");
        });

        endpoints.MapDelete("/api/wireless/peers/{pairingId}", (string pairingId, ServerWirelessLinkService wireless) =>
        {
            wireless.RemovePairing(pairingId);
            return Results.Ok(wireless.GetStatus());
        });

        return endpoints;
    }
}
