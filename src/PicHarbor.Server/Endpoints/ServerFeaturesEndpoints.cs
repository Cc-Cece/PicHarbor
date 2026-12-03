using System.Diagnostics;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using PicHarbor.Server.WatchFolder;

namespace PicHarbor.Server.Endpoints;

public static class ServerFeaturesEndpoints
{
    public static void MapServerFeaturesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/server/settings", (
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            ServerUpdateEnvironment updateEnv,
            ServerLaunchRuntimeState launchState) =>
        {
            ServerOnlySettings s = settingsStore.Snapshot().ServerOnly ?? new ServerOnlySettings();
            AutostartStatus auto = ServerLaunchManager.GetAutostartStatus(s.AutostartEnabled);
            ServerCliOptions cli = ServerCliOptions.Parse(updateEnv.StartupArgs ?? []);
            LaunchModeDecision? decision = launchState.LastDecision;
            return Results.Ok(new
            {
                port = options.Port,
                bindMode = options.BindMode,
                savedPort = s.ListenPort ?? 5080,
                savedBindMode = string.IsNullOrWhiteSpace(s.BindMode) ? ServerOptions.ModeLocal : s.BindMode,
                cliPortOverride = cli.PortOverride,
                cliBindOverride = cli.BindOverride,
                launchMode = ServerLaunchManager.NormalizeLaunchMode(s.LaunchMode),
                cliLaunchModeOverride = cli.LaunchModeOverride,
                effectiveLaunchMode = decision?.EffectiveMode ?? ServerLaunchManager.NormalizeLaunchMode(cli.LaunchModeOverride ?? s.LaunchMode),
                fellBackToBrowser = decision?.FellBackToBrowser ?? false,
                fallbackReason = decision?.FallbackReason,
                appWindowHintShown = s.AppWindowHintShown,
                appWindowFallbackHintShown = s.AppWindowFallbackHintShown,
                hasPassword = !passwordStore.IsSetupRequired,
                defaultUnlockDurationMinutes = s.DefaultUnlockDurationMinutes,
                autoBackupEnabledByDevice = s.AutoBackupEnabledByDevice ?? new Dictionary<string, bool>(),
                scheduledGoogleSyncEnabled = s.ScheduledGoogleSyncEnabled,
                scheduledGoogleSyncMode = s.ScheduledGoogleSyncMode,
                scheduledGoogleSyncDailyTime = s.ScheduledGoogleSyncDailyTime,
                scheduledGoogleSyncIntervalHours = s.ScheduledGoogleSyncIntervalHours,
                watchFolderEnabled = s.WatchFolderEnabled,
                watchFolderPath = s.WatchFolderPath,
                watchFolderSubdirMode = s.WatchFolderSubdirMode,
                watchFolderSourcePolicy = s.WatchFolderSourcePolicy,
                autostart = auto
            });
        });

        app.MapPost("/api/server/network", (
            UpdateServerNetworkRequest? body,
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            ServerUpdateEnvironment updateEnv,
            IHostApplicationLifetime lifetime) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            if (body.Port is < 1 or > 65535)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_PORT", "Port must be between 1 and 65535.");
            }

            string normalizedBind = (body.BindMode ?? "").Trim().ToLowerInvariant();
            if (normalizedBind is not (ServerOptions.ModeLocal or ServerOptions.ModeServer))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "BindMode must be 'local' or 'server'.");
            }

            if (normalizedBind == ServerOptions.ModeServer && passwordStore.IsSetupRequired)
            {
                return ApiError.Result(
                    StatusCodes.Status400BadRequest,
                    "PASSWORD_REQUIRED_FOR_LAN",
                    "A login password must be configured before enabling LAN (0.0.0.0) mode.");
            }

            // Probe port availability when switching to a different port.
            if (body.Port != options.Port
                && !ServerLaunchManager.TryProbePortAvailable(body.Port, normalizedBind, out string? probeErr))
            {
                return ApiError.Result(
                    StatusCodes.Status409Conflict,
                    "PORT_IN_USE",
                    probeErr ?? $"Port {body.Port} is already in use.");
            }

            settingsStore.UpdateServerOnly(cur => cur with
            {
                ListenPort = body.Port,
                BindMode = normalizedBind
            });

            bool restarting = false;
            if (body.Restart)
            {
                restarting = ScheduleSelfRestart(options, updateEnv, lifetime, stripNetworkOverrides: true);
            }

            string localUrl = $"http://127.0.0.1:{body.Port}/";
            return Results.Ok(new
            {
                ok = true,
                port = body.Port,
                bindMode = normalizedBind,
                restarting,
                localUrl
            });
        });

        app.MapPut("/api/server/settings", (UpdateServerOnlySettingsRequest? body, ServerSettingsStore settingsStore) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            ServerOnlySettings updated = settingsStore.UpdateServerOnly(cur =>
            {
                int unlockDur = body.DefaultUnlockDurationMinutes.HasValue
                    ? Math.Clamp(body.DefaultUnlockDurationMinutes.Value, 0, 525600)
                    : cur.DefaultUnlockDurationMinutes;
                Dictionary<string, bool> autoMap = body.AutoBackupEnabledByDevice is not null
                    ? new Dictionary<string, bool>(body.AutoBackupEnabledByDevice, StringComparer.OrdinalIgnoreCase)
                    : (cur.AutoBackupEnabledByDevice ?? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase));
                string syncMode = body.ScheduledGoogleSyncMode is "interval" or "daily"
                    ? body.ScheduledGoogleSyncMode
                    : cur.ScheduledGoogleSyncMode;
                string subdirMode = body.WatchFolderSubdirMode is "mirror" or "flatten"
                    ? body.WatchFolderSubdirMode
                    : cur.WatchFolderSubdirMode;
                string sourcePolicy = body.WatchFolderSourcePolicy is "keep" or "delete" or "move"
                    ? body.WatchFolderSourcePolicy
                    : cur.WatchFolderSourcePolicy;
                string? nextLaunchMode = !string.IsNullOrWhiteSpace(body.LaunchMode) && ServerLaunchManager.IsValidLaunchMode(body.LaunchMode)
                    ? ServerLaunchManager.NormalizeLaunchMode(body.LaunchMode)
                    : cur.LaunchMode;

                return cur with
                {
                    DefaultUnlockDurationMinutes = unlockDur,
                    AutoBackupEnabledByDevice = autoMap,
                    ScheduledGoogleSyncEnabled = body.ScheduledGoogleSyncEnabled ?? cur.ScheduledGoogleSyncEnabled,
                    ScheduledGoogleSyncMode = syncMode,
                    ScheduledGoogleSyncDailyTime = string.IsNullOrWhiteSpace(body.ScheduledGoogleSyncDailyTime)
                        ? cur.ScheduledGoogleSyncDailyTime
                        : body.ScheduledGoogleSyncDailyTime.Trim(),
                    ScheduledGoogleSyncIntervalHours = body.ScheduledGoogleSyncIntervalHours.HasValue
                        ? Math.Clamp(body.ScheduledGoogleSyncIntervalHours.Value, 1, 720)
                        : cur.ScheduledGoogleSyncIntervalHours,
                    WatchFolderEnabled = body.WatchFolderEnabled ?? cur.WatchFolderEnabled,
                    WatchFolderPath = body.WatchFolderPath is not null ? body.WatchFolderPath.Trim() : cur.WatchFolderPath,
                    WatchFolderSubdirMode = subdirMode,
                    WatchFolderSourcePolicy = sourcePolicy,
                    LaunchMode = nextLaunchMode
                };
            });

            return Results.Ok(new
            {
                defaultUnlockDurationMinutes = updated.DefaultUnlockDurationMinutes,
                autoBackupEnabledByDevice = updated.AutoBackupEnabledByDevice ?? new Dictionary<string, bool>(),
                scheduledGoogleSyncEnabled = updated.ScheduledGoogleSyncEnabled,
                scheduledGoogleSyncMode = updated.ScheduledGoogleSyncMode,
                scheduledGoogleSyncDailyTime = updated.ScheduledGoogleSyncDailyTime,
                scheduledGoogleSyncIntervalHours = updated.ScheduledGoogleSyncIntervalHours,
                watchFolderEnabled = updated.WatchFolderEnabled,
                watchFolderPath = updated.WatchFolderPath,
                watchFolderSubdirMode = updated.WatchFolderSubdirMode,
                watchFolderSourcePolicy = updated.WatchFolderSourcePolicy,
                launchMode = ServerLaunchManager.NormalizeLaunchMode(updated.LaunchMode)
            });
        });

        app.MapGet("/api/server/tokens", (ApiTokenService tokenService) =>
        {
            IReadOnlyList<PersistedApiToken> tokens = tokenService.ListTokens();
            return Results.Ok(new
            {
                tokens = tokens.Select(t => new
                {
                    id = t.Id,
                    name = t.Name,
                    prefix = t.Prefix,
                    createdAtUtc = t.CreatedAtUtc,
                    lastUsedAtUtc = t.LastUsedAtUtc
                })
            });
        });

        app.MapPost("/api/server/tokens", (CreateApiTokenRequest? body, ApiTokenService tokenService) =>
        {
            GeneratedApiToken created = tokenService.CreateToken(body?.Name ?? "API Token");
            return Results.Ok(new
            {
                id = created.Id,
                name = created.Name,
                token = created.PlaintextToken,
                prefix = created.Prefix,
                createdAtUtc = created.CreatedAtUtc
            });
        });

        app.MapDelete("/api/server/tokens/{id}", (string id, ApiTokenService tokenService) =>
        {
            bool removed = tokenService.RevokeToken(id);
            if (!removed)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "NOT_FOUND", "API token not found.");
            }

            return Results.Ok(new { revoked = true, id });
        });

        app.MapPost("/api/server/autostart", (SetAutostartRequest? body, ServerSettingsStore settingsStore) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            (bool ok, string msg) = ServerLaunchManager.SetAutostart(body.Enabled);
            if (!ok)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "AUTOSTART_FAILED", msg);
            }

            settingsStore.UpdateServerOnly(s => s with { AutostartEnabled = body.Enabled });
            return Results.Ok(new
            {
                ok = true,
                message = msg,
                autostart = ServerLaunchManager.GetAutostartStatus(body.Enabled)
            });
        });

        app.MapPost("/api/server/autostart/rollback", (ServerOptions options, ServerSettingsStore settingsStore) =>
        {
            (bool ok, string msg) = ServerLaunchManager.RollbackInstalledCopy(options.ResolveDataDir());
            if (!ok)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "ROLLBACK_FAILED", msg);
            }

            bool enabled = settingsStore.Snapshot().ServerOnly?.AutostartEnabled ?? false;
            return Results.Ok(new
            {
                ok = true,
                message = msg,
                autostart = ServerLaunchManager.GetAutostartStatus(enabled)
            });
        });

        // POST /api/ingest/upload — multipart upload into Watch Folder / Inbox pipeline
        app.MapPost("/api/ingest/upload", async (
            HttpRequest req,
            ServerSettingsStore settingsStore,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!req.HasFormContentType)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Multipart form-data is required.");
            }

            LibraryRoot? primary = registry.All.FirstOrDefault(r => r.IsPrimary && !r.IsInaccessible)
                ?? registry.All.FirstOrDefault(r => !r.IsInaccessible);
            if (primary is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "No accessible primary archive root.");
            }

            IFormCollection form = await req.ReadFormAsync(ct).ConfigureAwait(false);
            if (form.Files.Count == 0)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "At least one media file is required.");
            }

            PersistedServerSettings snap = settingsStore.Snapshot();
            ServerOnlySettings serverOnly = snap.ServerOnly ?? new ServerOnlySettings();

            string stagingRoot = !string.IsNullOrWhiteSpace(serverOnly.WatchFolderPath)
                ? Path.GetFullPath(serverOnly.WatchFolderPath)
                : Path.Combine(primary.RootPath, ".picharbor", "ingest-staging");
            Directory.CreateDirectory(stagingRoot);

            var savedFiles = new List<string>(form.Files.Count);
            foreach (IFormFile file in form.Files)
            {
                string safeName = Path.GetFileName(file.FileName);
                if (string.IsNullOrWhiteSpace(safeName))
                {
                    continue;
                }

                string targetPath = Path.Combine(stagingRoot, safeName);
                if (File.Exists(targetPath))
                {
                    targetPath = Path.Combine(stagingRoot, $"{Path.GetFileNameWithoutExtension(safeName)}_{Guid.NewGuid():N}{Path.GetExtension(safeName)}");
                }

                await using FileStream fs = File.Create(targetPath);
                await file.CopyToAsync(fs, ct).ConfigureAwait(false);
                savedFiles.Add(targetPath);
            }

            string effectivePolicy = !string.IsNullOrWhiteSpace(serverOnly.WatchFolderPath)
                ? serverOnly.WatchFolderSourcePolicy
                : "delete";

            WatchFolderImportResult res = await WatchFolderImporter.ImportFilesAsync(
                savedFiles,
                stagingRoot,
                primary.RootPath,
                snap.Preferences?.OrganizeScheme ?? "month",
                serverOnly.WatchFolderSubdirMode,
                effectivePolicy,
                stabilityDelayMs: 0,
                cancellationToken: ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                added = res.Added,
                duplicates = res.Duplicates,
                failed = res.Failed
            });
        });

        // POST /api/backup/trigger — trigger Watch Folder, all devices, or immediate Google Photos sync
        app.MapPost("/api/backup/trigger", async (
            TriggerBackupRequest? body,
            ServerSettingsStore settingsStore,
            LibraryRootRegistry registry,
            AutomationBackgroundService automation,
            CancellationToken ct) =>
        {
            string scope = (body?.Scope ?? "inbox").Trim().ToLowerInvariant();
            PersistedServerSettings snap = settingsStore.Snapshot();
            ServerOnlySettings serverOnly = snap.ServerOnly ?? new ServerOnlySettings();

            if (scope is "google_sync" or "google" or "googlephotos")
            {
                TaskOperationResult res = automation.StartGoogleSyncTask(snap);
                if (!res.Succeeded)
                {
                    return ApiError.Result(StatusCodes.Status400BadRequest, res.ErrorCode ?? "SYNC_FAILED", res.ErrorMessage ?? "Failed to start Google Photos sync.");
                }

                return Results.Ok(new { scope, taskId = res.Task?.TaskId, task = res.Task });
            }

            LibraryRoot? root = !string.IsNullOrWhiteSpace(body?.LibraryId) && registry.TryGet(body.LibraryId, out LibraryRoot? found)
                ? found
                : (registry.All.FirstOrDefault(r => r.IsPrimary && !r.IsInaccessible) ?? registry.All.FirstOrDefault(r => !r.IsInaccessible));
            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "No accessible library root.");
            }

            WatchFolderImportResult? importResult = null;
            if ((scope is "inbox" or "watchfolder" or "all")
                && !string.IsNullOrWhiteSpace(serverOnly.WatchFolderPath)
                && Directory.Exists(serverOnly.WatchFolderPath))
            {
                importResult = await WatchFolderImporter.ImportDirectoryAsync(
                    serverOnly.WatchFolderPath,
                    root.RootPath,
                    snap.Preferences?.OrganizeScheme ?? "month",
                    serverOnly.WatchFolderSubdirMode,
                    serverOnly.WatchFolderSourcePolicy,
                    stabilityDelayMs: 0,
                    cancellationToken: ct).ConfigureAwait(false);
            }

            return Results.Ok(new
            {
                scope,
                taskId = $"trigger-{Guid.NewGuid():N}",
                inbox = importResult
            });
        });

        app.MapGet("/api/server/update/status", (ServerSelfUpdateService updateService) =>
            Results.Ok(updateService.GetStatus()));

        app.MapPost("/api/server/update/check", async (ServerSelfUpdateService updateService, CancellationToken ct) =>
            Results.Ok(await updateService.CheckAsync(isAuto: false, ct).ConfigureAwait(false)));

        app.MapPost("/api/server/update/download", async (ServerSelfUpdateService updateService, CancellationToken ct) =>
            Results.Ok(await updateService.StartDownloadAsync(ct).ConfigureAwait(false)));

        app.MapPost("/api/server/update/install", (ServerSelfUpdateService updateService) =>
        {
            (bool ok, string? errCode, string? msg, ServerUpdateStatusDto status) = updateService.ApplyAndRestart();
            if (!ok)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, errCode ?? "UPDATE_INSTALL_FAILED", msg ?? "Update install failed.");
            }
            return Results.Ok(new { restarting = true, message = msg, status });
        });

        app.MapPost("/api/server/update/skip", (SkipServerUpdateRequest? body, ServerSelfUpdateService updateService) =>
            Results.Ok(updateService.SkipVersion(body?.Version)));

        app.MapPost("/api/server/launch-hint/ack", (AckLaunchHintRequest? body, ServerSettingsStore settingsStore) =>
        {
            string kind = (body?.Kind ?? "app").Trim().ToLowerInvariant();
            if (kind is not ("app" or "fallback"))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "kind must be 'app' or 'fallback'.");
            }

            ServerOnlySettings updated = settingsStore.UpdateServerOnly(cur => kind == "fallback"
                ? cur with { AppWindowFallbackHintShown = true }
                : cur with { AppWindowHintShown = true });
            return Results.Ok(new
            {
                ok = true,
                appWindowHintShown = updated.AppWindowHintShown,
                appWindowFallbackHintShown = updated.AppWindowFallbackHintShown
            });
        });

        app.MapPost("/api/server/restart", (
            ServerOptions options,
            ServerUpdateEnvironment updateEnv,
            IHostApplicationLifetime lifetime) =>
        {
            bool restarting = ScheduleSelfRestart(options, updateEnv, lifetime, stripNetworkOverrides: false);
            return Results.Ok(new
            {
                ok = true,
                restarting,
                url = $"http://127.0.0.1:{options.Port}/"
            });
        });

        app.MapPost("/api/server/stop", (IHostApplicationLifetime lifetime) =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                lifetime.StopApplication();
            });
            return Results.Ok(new { stopping = true });
        });
    }

    internal static bool ScheduleSelfRestart(
        ServerOptions options,
        ServerUpdateEnvironment updateEnv,
        IHostApplicationLifetime lifetime,
        bool stripNetworkOverrides)
    {
        string? exePath = updateEnv.ExecutablePathOverride ?? Environment.ProcessPath;
        bool isRealExecutable = !string.IsNullOrWhiteSpace(exePath)
            && File.Exists(exePath)
            && !Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

        if (updateEnv.ShutdownTrigger is not null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                updateEnv.ShutdownTrigger();
            });
            return true;
        }

        if (!isRealExecutable)
        {
            return false;
        }

        string dataDir = options.ResolveDataDir();
        PidRecord? rec = ServerLaunchManager.ReadRunningInstance(dataDir);
        IReadOnlyList<string> restartArgs = ServerLaunchManager.BuildRestartLaunchArgs(
            rec,
            dataDir,
            updateEnv.StartupArgs,
            stripNetworkOverrides: stripNetworkOverrides);

        lifetime.ApplicationStopped.Register(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath!,
                    UseShellExecute = OperatingSystem.IsWindows(),
                    CreateNoWindow = !OperatingSystem.IsWindows(),
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                if (psi.UseShellExecute)
                {
                    psi.Arguments = string.Join(" ", restartArgs.Select(a =>
                        a.Contains(' ') || a.Contains('"') ? $"\"{a.Replace("\"", "\\\"")}\"" : a));
                }
                else
                {
                    foreach (string a in restartArgs) psi.ArgumentList.Add(a);
                }

                Process.Start(psi);
            }
            catch
            {
            }
        });

        _ = Task.Run(async () =>
        {
            await Task.Delay(250).ConfigureAwait(false);
            lifetime.StopApplication();
        });
        return true;
    }

    public sealed record UpdateServerOnlySettingsRequest(
        int? DefaultUnlockDurationMinutes = null,
        Dictionary<string, bool>? AutoBackupEnabledByDevice = null,
        bool? ScheduledGoogleSyncEnabled = null,
        string? ScheduledGoogleSyncMode = null,
        string? ScheduledGoogleSyncDailyTime = null,
        int? ScheduledGoogleSyncIntervalHours = null,
        bool? WatchFolderEnabled = null,
        string? WatchFolderPath = null,
        string? WatchFolderSubdirMode = null,
        string? WatchFolderSourcePolicy = null,
        string? LaunchMode = null);

    public sealed record AckLaunchHintRequest(string? Kind = "app");

    public sealed record CreateApiTokenRequest(string? Name = null);
    public sealed record SetAutostartRequest(bool Enabled);
    public sealed record TriggerBackupRequest(string? Scope = "inbox", string? LibraryId = null);
    public sealed record SkipServerUpdateRequest(string? Version = null);
    public sealed record UpdateServerNetworkRequest(int Port, string? BindMode = null, bool Restart = true);
}
