using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.AppServices.Scope;
using PicHarbor.Core.Organize;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Search;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record GooglePhotosLoginRequest(
    string? OAuthCookie = null,
    string? AuthData = null,
    string? Proxy = null);

public sealed record GooglePhotosBrowserLoginRequest(string? Proxy = null, string? Method = null);

public sealed record GooglePhotosProxyRequest(string? Proxy);

public sealed record GooglePhotosEstimateRequest(
    string? LibraryId = null,
    string? ScopeMode = null,
    List<string>? SelectedSubfolders = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null,
    string? CustomTargetPath = null,
    List<string>? TargetRelativePaths = null);

public static class GooglePhotosEndpoints
{
    public static IEndpointRouteBuilder MapGooglePhotosEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/google-photos/auth/status", (
            GooglePhotosCredentialStore store,
            GoogleBrowserLoginService browserLogin,
            HttpContext context) =>
        {
            GooglePhotosCredentialSnapshot snap = store.GetSnapshot();
            IReadOnlyList<string> methods = browserLogin.GetAvailableMethods(context);
            return Results.Ok(new
            {
                connected = snap.Connected,
                email = snap.Email,
                proxy = snap.Proxy,
                authUrl = GooglePhotosCredentialStore.EmbeddedSetupUrl,
                browserLoginAvailable = methods.Count > 0,
                availableLoginMethods = methods,
                preferredLoginMethod = browserLogin.GetPreferredMethod(context)
            });
        });

        endpoints.MapPost("/api/google-photos/auth/browser-login", (
            GooglePhotosBrowserLoginRequest? body,
            GoogleBrowserLoginService browserLogin,
            HttpContext context) =>
        {
            var result = browserLogin.TryStart(context, body?.Proxy, body?.Method);
            if (!result.Started)
            {
                return ApiError.Result(
                    result.StatusCode,
                    result.ErrorCode ?? "BROWSER_LOGIN_DISABLED",
                    result.ErrorMessage ?? "Browser login is unavailable.");
            }

            IReadOnlyList<string> methods = browserLogin.GetAvailableMethods(context);
            return Results.Json(new
            {
                state = result.Status.State,
                method = result.Status.Method,
                email = result.Status.Email,
                errorCode = result.Status.ErrorCode,
                errorMessage = result.Status.ErrorMessage,
                startedAt = result.Status.StartedAt,
                finishedAt = result.Status.FinishedAt,
                browserLoginAvailable = methods.Count > 0,
                availableLoginMethods = methods,
                preferredLoginMethod = browserLogin.GetPreferredMethod(context)
            }, statusCode: result.StatusCode);
        });

        endpoints.MapGet("/api/google-photos/auth/browser-login/status", (
            GoogleBrowserLoginService browserLogin,
            HttpContext context) =>
        {
            GoogleBrowserLoginStatus status = browserLogin.GetStatus();
            IReadOnlyList<string> methods = browserLogin.GetAvailableMethods(context);
            return Results.Ok(new
            {
                state = status.State,
                method = status.Method,
                email = status.Email,
                errorCode = status.ErrorCode,
                errorMessage = status.ErrorMessage,
                startedAt = status.StartedAt,
                finishedAt = status.FinishedAt,
                browserLoginAvailable = methods.Count > 0,
                availableLoginMethods = methods,
                preferredLoginMethod = browserLogin.GetPreferredMethod(context)
            });
        });

        endpoints.MapPost("/api/google-photos/auth/browser-login/cancel", (
            GoogleBrowserLoginService browserLogin,
            HttpContext context) =>
        {
            GoogleBrowserLoginStatus status = browserLogin.Cancel();
            IReadOnlyList<string> methods = browserLogin.GetAvailableMethods(context);
            return Results.Ok(new
            {
                state = status.State,
                method = status.Method,
                email = status.Email,
                errorCode = status.ErrorCode,
                errorMessage = status.ErrorMessage,
                startedAt = status.StartedAt,
                finishedAt = status.FinishedAt,
                browserLoginAvailable = methods.Count > 0,
                availableLoginMethods = methods,
                preferredLoginMethod = browserLogin.GetPreferredMethod(context)
            });
        });

        endpoints.MapPost("/api/google-photos/auth/login", async (
            GooglePhotosLoginRequest? body,
            GooglePhotosCredentialStore store,
            IGooglePhotosEngine engine,
            CancellationToken ct) =>
        {
            if (body is null || (string.IsNullOrWhiteSpace(body.OAuthCookie) && string.IsNullOrWhiteSpace(body.AuthData)))
            {
                return ApiError.Result(
                    StatusCodes.Status400BadRequest,
                    "INVALID_REQUEST",
                    "Provide either an oauth_token cookie from EmbeddedSetup or reusable auth_data.");
            }

            string effectiveProxy = body.Proxy is not null ? body.Proxy.Trim() : store.GetSnapshot().Proxy;
            var config = new GooglePhotosSyncConfig
            {
                AuthMethod = !string.IsNullOrWhiteSpace(body.OAuthCookie)
                    ? GooglePhotosAuthMethod.OAuthCookie
                    : GooglePhotosAuthMethod.AndroidAuthData,
                OAuthTokenCookie = body.OAuthCookie?.Trim() ?? "",
                AuthData = body.AuthData?.Trim() ?? "",
                Proxy = effectiveProxy
            };

            GooglePhotosAuthTestResult result = await engine.TestAuthAsync(config, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                return ApiError.Result(
                    StatusCodes.Status401Unauthorized,
                    "GOOGLE_AUTH_FAILED",
                    result.ErrorMessage ?? "Google Photos authentication failed.");
            }

            string persistedCredential = !string.IsNullOrWhiteSpace(result.ExchangedAuthData)
                ? result.ExchangedAuthData!
                : config.EffectiveAuthCredential;

            GooglePhotosCredentialSnapshot saved = store.SaveAuthorized(persistedCredential, result.Email, body.Proxy);
            return Results.Ok(new
            {
                connected = saved.Connected,
                email = saved.Email,
                proxy = saved.Proxy
            });
        });

        endpoints.MapPost("/api/google-photos/auth/logout", (GooglePhotosCredentialStore store) =>
        {
            store.ClearAuth();
            return Results.Ok(new { connected = false, email = (string?)null });
        });

        endpoints.MapPost("/api/google-photos/proxy", async (
            GooglePhotosProxyRequest? body,
            GooglePhotosCredentialStore store,
            IGooglePhotosEngine engine,
            CancellationToken ct) =>
        {
            string rawProxy = body?.Proxy?.Trim() ?? "";
            if (string.IsNullOrEmpty(rawProxy))
            {
                store.SaveProxy("");
                return Results.Ok(new { ok = true, proxy = "", message = "Proxy cleared." });
            }

            GooglePhotosProxyTestResult result = await engine.TestProxyAsync(rawProxy, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                return ApiError.Result(
                    StatusCodes.Status400BadRequest,
                    "GOOGLE_PROXY_FAILED",
                    result.Message ?? "Proxy test failed.");
            }

            string normalized = !string.IsNullOrWhiteSpace(result.NormalizedProxy) ? result.NormalizedProxy! : rawProxy;
            store.SaveProxy(normalized);
            return Results.Ok(new { ok = true, proxy = normalized, message = result.Message });
        });

        endpoints.MapGet("/api/google-photos/subfolders", (
            string? libraryId,
            LibraryRootRegistry registry) =>
        {
            registry.Refresh();
            LibraryRoot? root = string.IsNullOrWhiteSpace(libraryId)
                ? registry.GetPrimaryRoot()
                : (registry.TryGet(libraryId, out LibraryRoot? found) ? found : null);

            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Archive library not found.");
            }

            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            if (!Directory.Exists(root.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return Results.Ok(new { libraryId = root.Id, subfolders = Array.Empty<object>() });
            }

            IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(root.RootPath);
            List<SubfolderTreeNode> tree = SubfolderTreeService.BuildTree(manifest.Select(m => m.DestPath));
            return Results.Ok(new
            {
                libraryId = root.Id,
                subfolders = tree.Select(ToSubfolderDto).ToList()
            });
        });

        endpoints.MapPost("/api/google-photos/estimate", (
            GooglePhotosEstimateRequest? body,
            LibraryRootRegistry registry,
            GooglePhotosScopeService scopeService) =>
        {
            body ??= new GooglePhotosEstimateRequest();
            registry.Refresh();
            LibraryRoot? root = string.IsNullOrWhiteSpace(body.LibraryId)
                ? registry.GetPrimaryRoot()
                : (registry.TryGet(body.LibraryId, out LibraryRoot? found) ? found : null);

            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Archive library not found.");
            }

            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            GooglePhotosScopeMode mode = ParseScopeMode(body.ScopeMode, body.TargetRelativePaths, body.CustomTargetPath);

            if (mode == GooglePhotosScopeMode.CustomTarget)
            {
                if (string.IsNullOrWhiteSpace(body.CustomTargetPath) || !Path.IsPathFullyQualified(body.CustomTargetPath.Trim()))
                {
                    return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A fully qualified customTargetPath is required.");
                }
            }

            if (body.TargetRelativePaths is { Count: > 0 })
            {
                foreach (string rel in body.TargetRelativePaths)
                {
                    if (!SafePathGuard.TryResolveInsideRoot(root.RootPath, rel, out _))
                    {
                        return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Target relative path escapes the archive root.");
                    }
                }
            }

            var filters = new ScopeFilterSet
            {
                SelectedSubfolders = body.SelectedSubfolders is { Count: > 0 }
                    ? new HashSet<string>(body.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                    : null,
                DateFrom = body.DateFrom?.LocalDateTime.Date,
                DateTo = body.DateTo?.LocalDateTime.Date
            };

            GooglePhotosScopeEstimate estimate = scopeService.EstimateScope(
                root.RootPath,
                mode,
                body.CustomTargetPath?.Trim() ?? "",
                filters);

            int itemCount = estimate.TotalFiles;
            if (mode != GooglePhotosScopeMode.CustomTarget && estimate.TotalFiles > 0)
            {
                try
                {
                    IReadOnlyList<ManifestSearchRow> rows = ArchiveRepository.ReadLibrarySearchRows(root.RootPath);
                    int liveVideoCount = LivePhotoDetector.FindLibraryPairs(rows)
                        .Select(p => p.Video)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count();
                    if (mode == GooglePhotosScopeMode.All && !filters.HasDateFilter && filters.SelectedSubfolders is null)
                    {
                        itemCount = Math.Max(0, estimate.TotalFiles - liveVideoCount);
                    }
                }
                catch
                {
                    // Fall back to TotalFiles if live-pair folding cannot be computed.
                }
            }

            return Results.Ok(new
            {
                libraryId = root.Id,
                scopeMode = mode.ToString(),
                totalFiles = estimate.TotalFiles,
                itemCount,
                photoCount = estimate.PhotoCount,
                videoCount = estimate.VideoCount,
                totalBytes = estimate.TotalBytes,
                undatedCount = estimate.UndatedCandidateCount
            });
        });

        return endpoints;
    }

    internal static GooglePhotosScopeMode ParseScopeMode(
        string? rawMode,
        List<string>? targetRelativePaths,
        string? customTargetPath)
    {
        if (!string.IsNullOrWhiteSpace(rawMode))
        {
            return rawMode.Trim().ToLowerInvariant() switch
            {
                "manual" or "manualselection" or "selected" => GooglePhotosScopeMode.ManualSelection,
                "custom" or "customtarget" => GooglePhotosScopeMode.CustomTarget,
                _ => GooglePhotosScopeMode.All
            };
        }

        if (!string.IsNullOrWhiteSpace(customTargetPath))
        {
            return GooglePhotosScopeMode.CustomTarget;
        }

        if (targetRelativePaths is { Count: > 0 })
        {
            return GooglePhotosScopeMode.ManualSelection;
        }

        return GooglePhotosScopeMode.All;
    }

    internal static GooglePhotosAlbumMode ParseAlbumMode(string? rawMode) =>
        rawMode?.Trim().ToLowerInvariant() switch
        {
            "yearmonth" or "year-month" or "autoparentdir" or "auto" => GooglePhotosAlbumMode.AutoParentDir,
            "custom" or "customname" => GooglePhotosAlbumMode.CustomName,
            _ => GooglePhotosAlbumMode.None
        };

    private static object ToSubfolderDto(SubfolderTreeNode node) => new
    {
        name = node.Name,
        relativePath = node.RelativePath,
        children = node.Children.Select(ToSubfolderDto).ToList()
    };
}
