using System.Diagnostics;
using PicHarbor.Core.Journal;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record WizardProbeArchiveRequest(string? Path);

public sealed record WizardVerifyPasswordRequest(string? CurrentPassword);

public sealed record WizardApplyRequest(
    string? NewPassword = null,
    string? CurrentPassword = null,
    int? Port = null,
    string? BindMode = null,
    string? ArchivePath = null,
    bool? AutostartEnabled = null);

public static class WizardEndpoints
{
    public static IEndpointRouteBuilder MapWizardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/wizard/status", (
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            LibraryRootRegistry registry) =>
        {
            PersistedServerSettings snap = settingsStore.Snapshot();
            ServerOnlySettings s = snap.ServerOnly ?? new ServerOnlySettings();
            bool initialized = ServerLaunchManager.IsInitialized(options, snap);
            registry.Refresh();
            LibraryRoot? primary = registry.GetPrimaryRoot();
            AutostartStatus autostart = ServerLaunchManager.GetAutostartStatus(s.AutostartEnabled);

            int effectivePort = options.Port;
            int savedPort = s.ListenPort ?? effectivePort;
            string savedBindMode = !string.IsNullOrWhiteSpace(s.BindMode)
                ? s.BindMode
                : (initialized ? options.BindMode : ServerOptions.ModeServer);

            IReadOnlyList<string> lanIps = ServerLaunchManager.GetLocalLanAddresses();
            return Results.Ok(new
            {
                initialized,
                hasPassword = !passwordStore.IsSetupRequired,
                port = effectivePort,
                bindMode = options.BindMode,
                savedPort,
                savedBindMode,
                primaryArchivePath = primary?.RootPath ?? "",
                autostartSupported = autostart.Supported,
                autostartEnabled = s.AutostartEnabled,
                localUrl = $"http://127.0.0.1:{savedPort}/",
                lanUrls = lanIps.Select(ip => $"http://{ip}:{savedPort}/").ToArray()
            });
        });

        endpoints.MapPost("/api/wizard/probe-archive", (WizardProbeArchiveRequest? body) =>
        {
            string raw = body?.Path?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_ROOT_PATH", "Archive path must be an absolute path.");
            }

            string normalized = Path.GetFullPath(raw);
            bool exists = Directory.Exists(normalized);
            bool hasExistingArchive = exists && (
                File.Exists(TransferJournal.ResolveDatabasePath(normalized))
                || Directory.Exists(Path.Combine(normalized, ".picharbor")));

            return Results.Ok(new
            {
                valid = true,
                exists,
                hasExistingArchive,
                normalizedPath = normalized
            });
        });

        endpoints.MapPost("/api/wizard/verify-password", (
            WizardVerifyPasswordRequest? body,
            ServerPasswordStore passwordStore) =>
        {
            if (body is null || string.IsNullOrEmpty(body.CurrentPassword))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Current password is required.");
            }

            if (!PasswordHasher.IsValidFormat(passwordStore.CurrentHash)
                || !PasswordHasher.Verify(body.CurrentPassword, passwordStore.CurrentHash))
            {
                return ApiError.Result(StatusCodes.Status401Unauthorized, "AUTH_INVALID_CREDENTIALS", "Invalid password.");
            }

            return Results.Ok(new { ok = true });
        });

        endpoints.MapPost("/api/wizard/apply", (
            WizardApplyRequest? body,
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            SessionStore sessions,
            LibraryRootRegistry registry,
            ServerUpdateEnvironment updateEnv,
            ServerRemoteService remoteService,
            IHostApplicationLifetime lifetime,
            HttpContext context) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            PersistedServerSettings snap = settingsStore.Snapshot();
            bool wasInitialized = ServerLaunchManager.IsInitialized(options, snap);

            // 1. Validate password step
            bool wantsPasswordChange = !string.IsNullOrEmpty(body.NewPassword);
            if (!wasInitialized)
            {
                if (passwordStore.IsSetupRequired && !wantsPasswordChange)
                {
                    return ApiError.Result(StatusCodes.Status400BadRequest, "PASSWORD_TOO_SHORT", "A login password is required.");
                }
                if (wantsPasswordChange && body.NewPassword!.Length < ServerPasswordStore.MinimumPasswordLength)
                {
                    return ApiError.Result(
                        StatusCodes.Status400BadRequest,
                        "PASSWORD_TOO_SHORT",
                        $"Password must be at least {ServerPasswordStore.MinimumPasswordLength} characters.");
                }
            }
            else if (wantsPasswordChange)
            {
                if (string.IsNullOrEmpty(body.CurrentPassword)
                    || !PasswordHasher.IsValidFormat(passwordStore.CurrentHash)
                    || !PasswordHasher.Verify(body.CurrentPassword, passwordStore.CurrentHash))
                {
                    return ApiError.Result(StatusCodes.Status401Unauthorized, "AUTH_INVALID_CREDENTIALS", "Invalid current password.");
                }

                if (body.NewPassword!.Length < ServerPasswordStore.MinimumPasswordLength)
                {
                    return ApiError.Result(
                        StatusCodes.Status400BadRequest,
                        "PASSWORD_TOO_SHORT",
                        $"Password must be at least {ServerPasswordStore.MinimumPasswordLength} characters.");
                }
            }

            // 2. Validate network step
            ServerOnlySettings curServerOnly = snap.ServerOnly ?? new ServerOnlySettings();
            int targetPort = body.Port ?? (curServerOnly.ListenPort ?? options.Port);
            if (targetPort is < 1 or > 65535)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_PORT", "Port must be between 1 and 65535.");
            }

            string targetBindMode = !string.IsNullOrWhiteSpace(body.BindMode)
                ? body.BindMode.Trim().ToLowerInvariant()
                : (!string.IsNullOrWhiteSpace(curServerOnly.BindMode)
                    ? curServerOnly.BindMode.Trim().ToLowerInvariant()
                    : (wasInitialized ? options.BindMode : ServerOptions.ModeServer));
            if (targetBindMode is not (ServerOptions.ModeLocal or ServerOptions.ModeServer))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "BindMode must be 'local' or 'server'.");
            }

            if (targetPort != options.Port
                && !ServerLaunchManager.TryProbePortAvailable(targetPort, targetBindMode, out string? probeErr))
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "PORT_IN_USE", probeErr ?? $"Port {targetPort} is already in use.");
            }

            // 3. Validate archive directory step
            string? requestedArchive = string.IsNullOrWhiteSpace(body.ArchivePath) ? null : body.ArchivePath.Trim();
            registry.Refresh();
            string currentPrimaryPath = registry.GetPrimaryRoot()?.RootPath ?? "";
            bool archiveChanging = requestedArchive is not null
                && !string.Equals(Path.GetFullPath(requestedArchive), string.IsNullOrEmpty(currentPrimaryPath) ? "" : Path.GetFullPath(currentPrimaryPath), StringComparison.OrdinalIgnoreCase);

            if (!wasInitialized && string.IsNullOrWhiteSpace(requestedArchive) && string.IsNullOrWhiteSpace(currentPrimaryPath))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_ROOT_PATH", "An archive directory path is required.");
            }

            if (requestedArchive is not null && !Path.IsPathFullyQualified(requestedArchive))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_ROOT_PATH", "Archive path must be an absolute path.");
            }

            if (wasInitialized && archiveChanging)
            {
                if (string.IsNullOrEmpty(body.CurrentPassword)
                    || !PasswordHasher.IsValidFormat(passwordStore.CurrentHash)
                    || !PasswordHasher.Verify(body.CurrentPassword, passwordStore.CurrentHash))
                {
                    return ApiError.Result(StatusCodes.Status401Unauthorized, "AUTH_INVALID_CREDENTIALS", "Invalid current password.");
                }
            }

            // --- Apply all validated changes ---
            bool passwordChanged = false;
            if (!wasInitialized)
            {
                if (passwordStore.IsSetupRequired && wantsPasswordChange)
                {
                    if (!passwordStore.TryCompleteSetup(body.NewPassword!, out string? err))
                    {
                        return ApiError.Result(StatusCodes.Status400BadRequest, err ?? "INVALID_REQUEST", "Could not configure password.");
                    }
                    passwordChanged = true;
                }
            }
            else if (wantsPasswordChange)
            {
                if (!passwordStore.TryChangePassword(body.CurrentPassword!, body.NewPassword!, out string? err))
                {
                    int status = err == "AUTH_INVALID_CREDENTIALS" ? StatusCodes.Status401Unauthorized : StatusCodes.Status400BadRequest;
                    return ApiError.Result(status, err ?? "INVALID_REQUEST", "Could not change password.");
                }
                passwordChanged = true;
                string? curToken = context.Request.Cookies[SessionStore.CookieName];
                sessions.RevokeAllExcept(curToken);
            }

            // Issue session cookie on first-run completion so the user enters the app signed in
            if (!wasInitialized)
            {
                AuthEndpoints.IssueSessionCookie(sessions, context);
            }

            bool archiveChanged = false;
            string effectiveArchivePath = currentPrimaryPath;
            if (requestedArchive is not null && (archiveChanging || !wasInitialized))
            {
                string fullArchive = Path.GetFullPath(requestedArchive);
                Directory.CreateDirectory(fullArchive);
                LibraryRoot added = registry.AddUserRoot(fullArchive);
                registry.TrySetPrimaryRoot(added.Id);
                effectiveArchivePath = added.RootPath;
                archiveChanged = true;
            }

            bool effectiveAutostart = curServerOnly.AutostartEnabled;
            if (body.AutostartEnabled.HasValue)
            {
                AutostartStatus autoStatus = ServerLaunchManager.GetAutostartStatus(curServerOnly.AutostartEnabled);
                if (autoStatus.Supported)
                {
                    (bool ok, _) = ServerLaunchManager.SetAutostart(body.AutostartEnabled.Value);
                    if (ok)
                    {
                        effectiveAutostart = body.AutostartEnabled.Value;
                    }
                }
            }

            // Persist network settings, autostart, and SetupCompleted = true (never reset to false)
            settingsStore.UpdateServerOnly(cur => cur with
            {
                ListenPort = targetPort,
                BindMode = targetBindMode,
                AutostartEnabled = effectiveAutostart,
                SetupCompleted = true
            });

            if (!wasInitialized)
            {
                _ = Task.Run(() => remoteService.StartIfInitializedAsync(CancellationToken.None));
            }

            bool networkChanged = targetPort != options.Port
                || !string.Equals(targetBindMode, options.BindMode, StringComparison.OrdinalIgnoreCase);

            bool restarting = false;
            if (networkChanged)
            {
                string? exePath = updateEnv.ExecutablePathOverride ?? Environment.ProcessPath;
                bool isRealExecutable = !string.IsNullOrWhiteSpace(exePath)
                    && File.Exists(exePath)
                    && !Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

                if (updateEnv.ShutdownTrigger is not null)
                {
                    restarting = true;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                        updateEnv.ShutdownTrigger();
                    });
                }
                else if (isRealExecutable)
                {
                    restarting = true;
                    string dataDir = options.ResolveDataDir();
                    PidRecord? rec = ServerLaunchManager.ReadRunningInstance(dataDir);
                    IReadOnlyList<string> restartArgs = ServerLaunchManager.BuildRestartLaunchArgs(
                        rec,
                        dataDir,
                        updateEnv.StartupArgs,
                        stripNetworkOverrides: true);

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
                }
            }

            IReadOnlyList<string> lanIps = ServerLaunchManager.GetLocalLanAddresses();
            return Results.Ok(new
            {
                ok = true,
                initialized = true,
                port = targetPort,
                bindMode = targetBindMode,
                archivePath = effectiveArchivePath,
                autostartEnabled = effectiveAutostart,
                passwordChanged,
                archiveChanged,
                restarting,
                localUrl = $"http://127.0.0.1:{targetPort}/",
                lanUrls = targetBindMode == ServerOptions.ModeServer
                    ? lanIps.Select(ip => $"http://{ip}:{targetPort}/").ToArray()
                    : Array.Empty<string>()
            });
        });

        return endpoints;
    }
}
