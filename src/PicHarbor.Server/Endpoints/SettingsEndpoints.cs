using System.Net;
using System.Reflection;
using System.Text.Json;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record SetPrimaryRootRequest(string? RootId);

public sealed record AddStorageRootRequest(string? Path, string? Name = null);

public sealed record UpdatePreferencesRequest(
    string? OrganizeScheme = null,
    bool? GroupMediaByDevice = null,
    bool? RebackupDeletedPhotos = null,
    string? VerificationMode = null,
    bool? WirelessReceiveEnabled = null,
    bool? AutoCompleteLivePair = null,
    bool? AutoCompleteAaeSidecar = null,
    bool? AutoCompleteRawJpg = null,
    bool? SyncExifToLastWriteTime = null,
    bool? SyncExifToCreationTime = null,
    string? GooglePhotosProxy = null,
    int? GooglePhotosThreads = null,
    int? GooglePhotosTimeoutSeconds = null,
    int? GooglePhotosAutoRetryAttempts = null,
    string? GooglePhotosQuality = null,
    bool? GooglePhotosSkipExistingFilenames = null,
    string? GooglePhotosLiveStrategy = null,
    int? ReadTimeoutSeconds = null,
    bool? PreventSleepDuringTransfer = null,
    string? AndroidFtpHost = null,
    int? AndroidFtpPort = null,
    string? AndroidFtpUser = null,
    string? AndroidFtpPassword = null);

public static class SettingsEndpoints
{
    private static readonly HashSet<string> ValidOrganizeSchemes = new(StringComparer.OrdinalIgnoreCase)
        { "month", "year-month", "year", "day", "flat" };

    private static readonly HashSet<string> ValidVerificationModes = new(StringComparer.OrdinalIgnoreCase)
        { "fast", "normal", "strict" };

    private static readonly HashSet<string> ValidGoogleQualities = new(StringComparer.OrdinalIgnoreCase)
        { "unlimited", "original", "storageSaver" };

    private static readonly HashSet<string> ValidLiveStrategies = new(StringComparer.OrdinalIgnoreCase)
        { "motion", "applePair", "appleReconcile" };

    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings", (
            HttpContext httpContext,
            ISetupOriginChecker originChecker,
            LibraryRootRegistry registry,
            ServerOptions options,
            IVideoMediaProcessor videoProcessor) =>
        {
            registry.Refresh();
            bool localFs = !options.IsWideBind && originChecker.IsLoopback(httpContext);
            return Results.Ok(BuildSettingsPayload(registry, options, videoProcessor, localFs));
        });

        endpoints.MapGet("/api/settings/preferences", (ServerSettingsStore store) =>
        {
            PersistedServerSettings snap = store.Snapshot();
            return Results.Ok(ToPreferencesDto(snap));
        });

        endpoints.MapPut("/api/settings/preferences", (
            UpdatePreferencesRequest? body,
            ServerSettingsStore store,
            ServerWirelessLinkService wireless) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            if (body.OrganizeScheme is not null && !ValidOrganizeSchemes.Contains(body.OrganizeScheme.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid organizeScheme.");
            }

            if (body.VerificationMode is not null && !ValidVerificationModes.Contains(body.VerificationMode.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid verificationMode.");
            }

            if (body.GooglePhotosQuality is not null && !ValidGoogleQualities.Contains(body.GooglePhotosQuality.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid googlePhotosQuality.");
            }

            if (body.GooglePhotosLiveStrategy is not null && !ValidLiveStrategies.Contains(body.GooglePhotosLiveStrategy.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid googlePhotosLiveStrategy.");
            }

            PersistedServerSettings updated = store.Update(s =>
            {
                ServerPreferences prev = s.Preferences ?? new ServerPreferences();
                ServerPreferences next = prev with
                {
                    OrganizeScheme = body.OrganizeScheme is not null ? NormalizeOrganizeScheme(body.OrganizeScheme) : prev.OrganizeScheme,
                    GroupMediaByDevice = body.GroupMediaByDevice ?? prev.GroupMediaByDevice,
                    RebackupDeletedPhotos = body.RebackupDeletedPhotos ?? prev.RebackupDeletedPhotos,
                    VerificationMode = body.VerificationMode is not null ? body.VerificationMode.Trim().ToLowerInvariant() : prev.VerificationMode,
                    WirelessReceiveEnabled = body.WirelessReceiveEnabled ?? prev.WirelessReceiveEnabled,
                    AutoCompleteLivePair = body.AutoCompleteLivePair ?? prev.AutoCompleteLivePair,
                    AutoCompleteAaeSidecar = body.AutoCompleteAaeSidecar ?? prev.AutoCompleteAaeSidecar,
                    AutoCompleteRawJpg = body.AutoCompleteRawJpg ?? prev.AutoCompleteRawJpg,
                    SyncExifToLastWriteTime = body.SyncExifToLastWriteTime ?? prev.SyncExifToLastWriteTime,
                    SyncExifToCreationTime = body.SyncExifToCreationTime ?? prev.SyncExifToCreationTime,
                    GooglePhotosThreads = body.GooglePhotosThreads.HasValue
                        ? Math.Clamp(body.GooglePhotosThreads.Value, 1, 6)
                        : prev.GooglePhotosThreads,
                    GooglePhotosTimeoutSeconds = body.GooglePhotosTimeoutSeconds.HasValue
                        ? Math.Clamp(body.GooglePhotosTimeoutSeconds.Value, 30, 120)
                        : prev.GooglePhotosTimeoutSeconds,
                    GooglePhotosAutoRetryAttempts = body.GooglePhotosAutoRetryAttempts.HasValue
                        ? Math.Clamp(body.GooglePhotosAutoRetryAttempts.Value, 1, 5)
                        : prev.GooglePhotosAutoRetryAttempts,
                    GooglePhotosQuality = body.GooglePhotosQuality is not null
                        ? NormalizeGoogleQuality(body.GooglePhotosQuality)
                        : prev.GooglePhotosQuality,
                    GooglePhotosSkipExistingFilenames = body.GooglePhotosSkipExistingFilenames ?? prev.GooglePhotosSkipExistingFilenames,
                    GooglePhotosLiveStrategy = body.GooglePhotosLiveStrategy is not null
                        ? NormalizeLiveStrategy(body.GooglePhotosLiveStrategy)
                        : prev.GooglePhotosLiveStrategy,
                    ReadTimeoutSeconds = body.ReadTimeoutSeconds.HasValue
                        ? Math.Clamp(body.ReadTimeoutSeconds.Value, 10, 120)
                        : prev.ReadTimeoutSeconds,
                    PreventSleepDuringTransfer = body.PreventSleepDuringTransfer ?? prev.PreventSleepDuringTransfer,
                    AndroidFtpHost = body.AndroidFtpHost is not null ? body.AndroidFtpHost.Trim() : prev.AndroidFtpHost,
                    AndroidFtpPort = body.AndroidFtpPort.HasValue
                        ? Math.Clamp(body.AndroidFtpPort.Value, 1, 65535)
                        : prev.AndroidFtpPort,
                    AndroidFtpUser = body.AndroidFtpUser is not null ? body.AndroidFtpUser.Trim() : prev.AndroidFtpUser,
                    AndroidFtpPasswordProtected = body.AndroidFtpPassword is not null
                        ? ServerSettingsStore.ProtectSecret(body.AndroidFtpPassword)
                        : prev.AndroidFtpPasswordProtected
                };

                return s with
                {
                    GooglePhotosProxy = body.GooglePhotosProxy is not null ? body.GooglePhotosProxy.Trim() : s.GooglePhotosProxy,
                    Preferences = next
                };
            });

            wireless.SyncArchiveFromSettings();
            return Results.Ok(ToPreferencesDto(updated));
        });

        endpoints.MapPost("/api/settings/primary-root", (
            SetPrimaryRootRequest? body,
            LibraryRootRegistry registry,
            ServerOptions options,
            IVideoMediaProcessor videoProcessor,
            ServerWirelessLinkService wireless) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.RootId))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "rootId is required.");
            }

            if (!registry.TrySetPrimaryRoot(body.RootId.Trim()))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ROOT_NOT_FOUND", $"Storage root '{body.RootId}' not found.");
            }

            wireless.SyncArchiveFromSettings();
            return Results.Ok(BuildSettingsPayload(registry, options, videoProcessor));
        });

        endpoints.MapPost("/api/settings/roots", (
            AddStorageRootRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An absolute storage root path is required.");
            }

            string rawPath = body.Path.Trim();
            if (!Path.IsPathFullyQualified(rawPath))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_ROOT_PATH", "Storage root path must be fully qualified.");
            }

            LibraryRoot added = registry.AddUserRoot(rawPath, body.Name);
            return Results.Created($"/api/settings/roots/{added.Id}", ToRootDto(added));
        });

        endpoints.MapDelete("/api/settings/roots/{id}", (string id, LibraryRootRegistry registry) =>
        {
            (bool removed, string? errorCode) = registry.RemoveUserRoot(id);
            if (!removed)
            {
                int status = errorCode == "CANNOT_REMOVE_BUILTIN_ROOT"
                    ? StatusCodes.Status409Conflict
                    : StatusCodes.Status404NotFound;
                return ApiError.Result(status, errorCode ?? "ROOT_NOT_FOUND", "Could not remove storage root.");
            }

            return Results.Ok(new { removed = true, id });
        });

        endpoints.MapGet("/api/settings/latest-version", async (ServerSettingsStore settingsStore, CancellationToken ct) =>
        {
            string currentVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
            const string releasePageUrl = "https://github.com/Cc-Cece/PicHarbor/releases";
            try
            {
                var handler = new HttpClientHandler();
                string? proxy = settingsStore.Snapshot().GooglePhotosProxy;
                if (!string.IsNullOrWhiteSpace(proxy))
                {
                    handler.Proxy = new WebProxy(proxy.Trim());
                    handler.UseProxy = true;
                }

                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PicHarbor-Server");
                using HttpResponseMessage resp = await http.GetAsync("https://api.github.com/repos/Cc-Cece/PicHarbor/releases/latest", ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return Results.Ok(new
                    {
                        currentVersion,
                        latestVersion = (string?)null,
                        hasUpdate = false,
                        releaseUrl = releasePageUrl,
                        error = $"HTTP {(int)resp.StatusCode}"
                    });
                }

                using JsonDocument doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
                string? tag = doc.RootElement.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
                string? htmlUrl = doc.RootElement.TryGetProperty("html_url", out JsonElement urlEl) ? urlEl.GetString() : releasePageUrl;
                string normalizedLatest = (tag ?? "").Trim().TrimStart('v', 'V');
                bool hasUpdate = Version.TryParse(normalizedLatest, out Version? vLatest)
                    && Version.TryParse(currentVersion, out Version? vCur)
                    && vLatest > vCur;

                return Results.Ok(new
                {
                    currentVersion,
                    latestVersion = string.IsNullOrWhiteSpace(normalizedLatest) ? tag : normalizedLatest,
                    hasUpdate,
                    releaseUrl = string.IsNullOrWhiteSpace(htmlUrl) ? releasePageUrl : htmlUrl,
                    error = (string?)null
                });
            }
            catch (Exception ex)
            {
                return Results.Ok(new
                {
                    currentVersion,
                    latestVersion = (string?)null,
                    hasUpdate = false,
                    releaseUrl = releasePageUrl,
                    error = ex.Message
                });
            }
        });

        return endpoints;
    }

    private static string NormalizeOrganizeScheme(string raw) =>
        raw.Trim().ToLowerInvariant();

    private static string NormalizeGoogleQuality(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "storagesaver" => "storageSaver",
            "original" => "original",
            _ => "unlimited"
        };

    private static string NormalizeLiveStrategy(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "motion" => "motion",
            "applereconcile" => "appleReconcile",
            _ => "applePair"
        };

    private static object ToPreferencesDto(PersistedServerSettings snap)
    {
        ServerPreferences p = snap.Preferences ?? new ServerPreferences();
        return new
        {
            organizeScheme = p.OrganizeScheme,
            groupMediaByDevice = p.GroupMediaByDevice,
            rebackupDeletedPhotos = p.RebackupDeletedPhotos,
            verificationMode = p.VerificationMode,
            wirelessReceiveEnabled = p.WirelessReceiveEnabled,
            autoCompleteLivePair = p.AutoCompleteLivePair,
            autoCompleteAaeSidecar = p.AutoCompleteAaeSidecar,
            autoCompleteRawJpg = p.AutoCompleteRawJpg,
            syncExifToLastWriteTime = p.SyncExifToLastWriteTime,
            syncExifToCreationTime = p.SyncExifToCreationTime,
            googlePhotosProxy = snap.GooglePhotosProxy ?? "",
            googlePhotosThreads = p.GooglePhotosThreads,
            googlePhotosTimeoutSeconds = p.GooglePhotosTimeoutSeconds,
            googlePhotosAutoRetryAttempts = p.GooglePhotosAutoRetryAttempts,
            googlePhotosQuality = p.GooglePhotosQuality,
            googlePhotosSkipExistingFilenames = p.GooglePhotosSkipExistingFilenames,
            googlePhotosLiveStrategy = p.GooglePhotosLiveStrategy,
            readTimeoutSeconds = p.ReadTimeoutSeconds,
            preventSleepDuringTransfer = p.PreventSleepDuringTransfer,
            androidFtpHost = p.AndroidFtpHost,
            androidFtpPort = p.AndroidFtpPort,
            androidFtpUser = p.AndroidFtpUser,
            androidFtpHasPassword = !string.IsNullOrEmpty(p.AndroidFtpPasswordProtected)
        };
    }

    private static object BuildSettingsPayload(
        LibraryRootRegistry registry,
        ServerOptions options,
        IVideoMediaProcessor videoProcessor,
        bool localFsAvailable = false)
    {
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        string platform = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "macos"
                : "linux";
        return new
        {
            primaryRootId = registry.PrimaryRootId,
            bindMode = options.BindMode,
            port = options.Port,
            version,
            platform,
            localFsAvailable,
            capabilities = new
            {
                libheif = LibHeifNativeDecoder.IsNativeLibraryAvailable(),
                ffmpeg = videoProcessor.IsAvailable
            },
            roots = registry.All.Select(ToRootDto).ToList()
        };
    }

    internal static object ToRootDto(LibraryRoot r) => new
    {
        id = r.Id,
        name = r.Name,
        rootPath = r.RootPath,
        storageRootPath = r.StorageRootPath,
        driveLetter = r.DriveLetter,
        totalBytes = r.TotalBytes,
        availableFreeBytes = r.AvailableFreeBytes,
        hasArchive = r.HasArchive,
        isInaccessible = r.IsInaccessible,
        accessState = r.AccessState,
        isPrimary = r.IsPrimary,
        isSystemDrive = r.IsSystemDrive,
        isUserAdded = r.IsUserAdded
    };
}
