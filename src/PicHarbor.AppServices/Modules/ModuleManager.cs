using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Configuration options for <see cref="ModuleManager"/>.
/// </summary>
public sealed class ModuleManagerOptions
{
    /// <summary>Root directory for installed modules, registry, settings, module data, and blacklist.</summary>
    public string ModulesRootDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PicHarbor",
        "modules");

    /// <summary>Host application version string passed to modules during handshake.</summary>
    public string HostVersion { get; init; } = "2.8.0";

    /// <summary>Maximum automatic restarts allowed after unexpected crashes within <see cref="CrashWindow"/>.</summary>
    public int MaxAutoRestarts { get; init; } = 3;

    /// <summary>Sliding time window in which crash restarts are counted against <see cref="MaxAutoRestarts"/>.</summary>
    public TimeSpan CrashWindow { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Delay before attempting an automatic restart after a crash.</summary>
    public TimeSpan RestartBackoff { get; init; } = TimeSpan.FromMilliseconds(350);

    /// <summary>Timeout for <c>module.initialize</c>, <c>module.start</c>, and <c>module.health</c>.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Timeout for graceful <c>module.stop</c> before force-killing the process tree.</summary>
    public TimeSpan GracefulStopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Timeout for <c>module.command.invoke</c> calls.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Interval between periodic <c>module.health</c> checks (<see cref="TimeSpan.Zero"/> disables timer).</summary>
    public TimeSpan HealthCheckInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum number of recent log entries retained in memory per module.</summary>
    public int MaxLogEntriesPerModule { get; init; } = 200;
}

/// <summary>
/// Core PicHarbor Module Framework v1 host manager.
/// Handles package installation (local directory or zip archive), official ECDSA signature verification,
/// local blacklist checks, lifecycle supervision, health checks, crash auto-restart with cap,
/// least-privilege capability enforcement, settings persistence + change notification, and event/command routing.
/// </summary>
public sealed class ModuleManager : IModuleHostCallbacks, IAsyncDisposable
{
    private static readonly JsonSerializerOptions RegistryJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly ModuleManagerOptions options;
    private readonly ModuleSignatureVerifier signatureVerifier;
    private readonly IModuleBlacklistStore blacklistStore;
    private readonly IModuleNetworkEgressProvider egressProvider;
    private readonly ModuleSettingsStore settingsStore;
    private readonly string installedRoot;
    private readonly string moduleDataRoot;
    private readonly string registryPath;
    private readonly object registryGate = new();
    private readonly ConcurrentDictionary<string, ModuleRuntimeSlot> slots = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource managerCts = new();
    private readonly Task? healthCheckLoopTask;
    private int disposed;

    /// <summary>Creates a new <see cref="ModuleManager"/>.</summary>
    public ModuleManager(
        ModuleManagerOptions? options = null,
        ModuleSignatureVerifier? signatureVerifier = null,
        IModuleBlacklistStore? blacklistStore = null,
        IModuleNetworkEgressProvider? egressProvider = null)
    {
        this.options = options ?? new ModuleManagerOptions();
        this.signatureVerifier = signatureVerifier ?? new ModuleSignatureVerifier();
        string root = Path.GetFullPath(this.options.ModulesRootDirectory);
        installedRoot = Path.Combine(root, "installed");
        moduleDataRoot = Path.Combine(root, "data");
        registryPath = Path.Combine(root, "registry.json");
        this.blacklistStore = blacklistStore ?? new JsonFileModuleBlacklistStore(Path.Combine(root, "blacklist.json"));
        this.egressProvider = egressProvider ?? new NotImplementedModuleNetworkEgressProvider();
        settingsStore = new ModuleSettingsStore(Path.Combine(root, "settings"));

        Directory.CreateDirectory(root);
        Directory.CreateDirectory(installedRoot);
        Directory.CreateDirectory(moduleDataRoot);

        LoadPersistedRegistry();

        if (this.options.HealthCheckInterval > TimeSpan.Zero)
        {
            healthCheckLoopTask = Task.Run(HealthCheckLoopAsync);
        }
    }

    /// <summary>Exposes the local blacklist store (for administrative/test inspection and future remote sync).</summary>
    public IModuleBlacklistStore Blacklist => blacklistStore;

    /// <summary>Exposes the network egress provider contract (stubbed in v1).</summary>
    public IModuleNetworkEgressProvider NetworkEgressProvider => egressProvider;

    /// <summary>Installs a module package from either a local directory or a <c>.zip</c> archive path.</summary>
    public Task<ModuleInfoSnapshot> InstallFromPathAsync(string sourcePath, bool overwrite = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ArchiveInvalid, "Package path is required.");
        }

        string fullPath = Path.GetFullPath(sourcePath);
        if (Directory.Exists(fullPath))
        {
            return InstallFromDirectoryAsync(fullPath, overwrite, ct);
        }

        if (File.Exists(fullPath) && fullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return InstallFromZipAsync(fullPath, overwrite, ct);
        }

        throw new ModuleFrameworkException(
            ModuleErrorCodes.ArchiveInvalid,
            $"Package path '{sourcePath}' must be an existing directory or .zip archive.");
    }

    /// <summary>Installs a verified module package from a <c>.zip</c> archive file.</summary>
    public async Task<ModuleInfoSnapshot> InstallFromZipAsync(string zipFilePath, bool overwrite = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ArchiveInvalid, $"Zip package '{zipFilePath}' was not found.");
        }

        await using FileStream stream = File.OpenRead(zipFilePath);
        return await InstallFromZipStreamAsync(stream, overwrite, ct).ConfigureAwait(false);
    }

    /// <summary>Installs a verified module package from a <c>.zip</c> stream (e.g., HTTP file upload).</summary>
    public async Task<ModuleInfoSnapshot> InstallFromZipStreamAsync(Stream zipStream, bool overwrite = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(zipStream);

        string stagingDir = Path.Combine(Path.GetTempPath(), "picharbor-mod-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            ExtractZipSafely(zipStream, stagingDir);
            string packageRoot = ResolveExtractedPackageRoot(stagingDir);
            return await InstallFromDirectoryAsync(packageRoot, overwrite, ct).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    /// <summary>Installs a verified module package from a local directory.</summary>
    public async Task<ModuleInfoSnapshot> InstallFromDirectoryAsync(string sourceDirectory, bool overwrite = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ArchiveInvalid, $"Package directory '{sourceDirectory}' was not found.");
        }

        // 1. Parse and validate manifest (including host API compatibility).
        ModuleManifest manifest = ModuleManifestParser.LoadFromDirectory(sourceDirectory);

        // 2. Enforce official ECDSA signature gate and full package integrity.
        ModuleSignatureVerificationResult sigResult = signatureVerifier.VerifyPackageDirectory(sourceDirectory, manifest);

        // 3. Check local blacklist checkpoint before installing.
        ModuleBlacklistMatch blMatch = blacklistStore.Check(manifest.Id, manifest.Version);
        if (blMatch.IsBlacklisted)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ModuleBlacklisted,
                $"Module '{manifest.Id}' v{manifest.Version} is blacklisted: {blMatch.Entry?.Reason ?? "Blocked by policy."}");
        }

        if (slots.TryGetValue(manifest.Id, out ModuleRuntimeSlot? existing))
        {
            if (!overwrite)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ModuleAlreadyInstalled,
                    $"Module '{manifest.Id}' is already installed. Uninstall first or specify overwrite.");
            }

            await existing.Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await StopProcessHostUnlockedAsync(existing, ct).ConfigureAwait(false);
            }
            finally
            {
                existing.Gate.Release();
            }
        }

        string targetDir = GetInstalledModuleDirectory(manifest.Id);
        string stagingCopy = targetDir + ".installing-" + Guid.NewGuid().ToString("N");
        try
        {
            CopyDirectory(sourceDirectory, stagingCopy);
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            Directory.Move(stagingCopy, targetDir);
        }
        catch
        {
            TryDeleteDirectory(stagingCopy);
            throw;
        }

        settingsStore.InitializeDefaults(manifest);

        var record = new ModuleRegistryRecord
        {
            Id = manifest.Id,
            Version = manifest.Version,
            Enabled = false,
            HasBeenEnabled = false,
            InstalledAtUtc = DateTimeOffset.UtcNow,
            SignatureKeyId = sigResult.KeyId,
            TrustTier = sigResult.TrustTier
        };

        var slot = new ModuleRuntimeSlot(manifest, record, targetDir, options.MaxLogEntriesPerModule)
        {
            State = ModuleLifecycleState.NotEnabled
        };
        slot.AppendLog(new ModuleLogEntry(
            DateTimeOffset.UtcNow,
            "info",
            "host",
            $"Installed module '{manifest.Id}' v{manifest.Version} (key: {sigResult.KeyId}, files: {sigResult.VerifiedFileCount})."));

        slots[manifest.Id] = slot;
        SaveRegistry();

        return BuildSnapshot(slot);
    }

    /// <summary>Enables an installed module, launching its isolated process and completing handshake.</summary>
    public async Task<ModuleInfoSnapshot> EnableAsync(string moduleId, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Check local blacklist checkpoint on enable!
            ModuleBlacklistMatch blMatch = blacklistStore.Check(slot.Manifest.Id, slot.Manifest.Version);
            if (blMatch.IsBlacklisted)
            {
                await StopProcessHostUnlockedAsync(slot, ct).ConfigureAwait(false);
                slot.Record.Enabled = false;
                slot.State = ModuleLifecycleState.Disabled;
                slot.DisabledReason = blMatch.Entry?.Reason ?? "Blocked by local blacklist.";
                slot.LastError = slot.DisabledReason;
                slot.AppendLog(new ModuleLogEntry(DateTimeOffset.UtcNow, "error", "host", $"Enable rejected (blacklisted): {slot.DisabledReason}"));
                SaveRegistry();
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ModuleBlacklisted,
                    $"Module '{slot.Manifest.Id}' v{slot.Manifest.Version} is blacklisted: {slot.DisabledReason}");
            }

            if (slot.State == ModuleLifecycleState.Running && slot.Host is not null)
            {
                return BuildSnapshot(slot);
            }

            if (!ModuleExecutionLayers.SupportedV1.Contains(slot.Manifest.Execution?.Kind ?? ""))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.UnsupportedExecutionLayer,
                    $"Module '{slot.Manifest.Id}' targets execution layer '{slot.Manifest.Execution?.Kind ?? "unknown"}', which is not executed by host v1.");
            }

            // Re-verify package signature/integrity on disk before execution (defense-in-depth).
            signatureVerifier.VerifyPackageDirectory(slot.PackageDirectory, slot.Manifest);

            // Reset crash window counters on explicit manual enable.
            slot.DisabledReason = null;
            slot.LastError = null;
            slot.ClearRecentRestartWindow();

            await StartProcessHostUnlockedAsync(slot, isAutoRestart: false, ct).ConfigureAwait(false);

            slot.Record.Enabled = true;
            slot.Record.HasBeenEnabled = true;
            slot.State = ModuleLifecycleState.Running;
            SaveRegistry();
            return BuildSnapshot(slot);
        }
        catch (ModuleFrameworkException ex) when (ex.ErrorCode is ModuleErrorCodes.HandshakeFailed or ModuleErrorCodes.ProcessStartFailed)
        {
            slot.Record.Enabled = false;
            slot.State = ModuleLifecycleState.Crashed;
            slot.LastError = ex.Message;
            slot.RecordCrash(new ModuleCrashRecord(DateTimeOffset.UtcNow, null, ex.Message, 0));
            SaveRegistry();
            throw;
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    /// <summary>Disables a module, gracefully stopping its process if running.</summary>
    public async Task<ModuleInfoSnapshot> DisableAsync(string moduleId, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            slot.Record.Enabled = false;
            await StopProcessHostUnlockedAsync(slot, ct).ConfigureAwait(false);

            if (slot.State != ModuleLifecycleState.Disabled)
            {
                slot.State = slot.Record.HasBeenEnabled
                    ? ModuleLifecycleState.Stopped
                    : ModuleLifecycleState.NotEnabled;
            }

            slot.AppendLog(new ModuleLogEntry(DateTimeOffset.UtcNow, "info", "host", $"Module '{slot.Manifest.Id}' stopped."));
            SaveRegistry();
            return BuildSnapshot(slot);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    /// <summary>Uninstalls a module, stopping its process first and removing its package and settings.</summary>
    public async Task UninstallAsync(string moduleId, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            slot.Record.Enabled = false;
            await StopProcessHostUnlockedAsync(slot, ct).ConfigureAwait(false);
            slots.TryRemove(moduleId, out _);
            SaveRegistry();
            TryDeleteDirectory(slot.PackageDirectory);
            TryDeleteDirectory(Path.Combine(moduleDataRoot, moduleId));
            settingsStore.Delete(moduleId);
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    /// <summary>Lists immutable snapshots of all installed modules ordered by module ID.</summary>
    public IReadOnlyList<ModuleInfoSnapshot> ListModules() =>
        slots.Values
            .OrderBy(s => s.Manifest.Id, StringComparer.Ordinal)
            .Select(BuildSnapshot)
            .ToList();

    /// <summary>Returns an immutable snapshot for a single installed module, or null if not found.</summary>
    public ModuleInfoSnapshot? GetModule(string moduleId) =>
        slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot) ? BuildSnapshot(slot) : null;

    /// <summary>Returns the current effective settings for an installed module.</summary>
    public JsonObject GetSettings(string moduleId)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        return settingsStore.LoadEffective(slot.Manifest);
    }

    /// <summary>
    /// Validates and persists a settings patch for <paramref name="moduleId"/>, and notifies the running
    /// module via <c>module.settings.changed</c> if any keys changed.
    /// </summary>
    public async Task<JsonObject> UpdateSettingsAsync(string moduleId, JsonObject patch, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        (JsonObject effective, List<string> changedKeys) = settingsStore.SavePatch(slot.Manifest, patch);

        if (changedKeys.Count > 0)
        {
            slot.AppendLog(new ModuleLogEntry(
                DateTimeOffset.UtcNow,
                "info",
                "host",
                $"Settings updated: {string.Join(", ", changedKeys)}."));

            ModuleProcessHost? activeHost = slot.Host;
            if (activeHost is not null && slot.State == ModuleLifecycleState.Running)
            {
                try
                {
                    await activeHost.NotifySettingsChangedAsync(effective, changedKeys, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    slot.AppendLog(new ModuleLogEntry(
                        DateTimeOffset.UtcNow,
                        "warn",
                        "host",
                        $"Failed to notify module of settings change: {ex.Message}"));
                }
            }
        }

        return effective;
    }

    /// <summary>Invokes a manifest-declared command on a running module.</summary>
    public async Task<JsonNode?> InvokeCommandAsync(string moduleId, string commandId, JsonObject? arguments = null, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        ModuleProcessHost? host = slot.Host;
        if (host is null || slot.State != ModuleLifecycleState.Running)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ModuleNotRunning,
                $"Module '{moduleId}' must be running to invoke command '{commandId}'.");
        }

        return await host.InvokeCommandAsync(commandId, arguments, ct).ConfigureAwait(false);
    }

    /// <summary>Publishes a host event to all running modules subscribed to <paramref name="topic"/>.</summary>
    public async Task PublishEventAsync(string topic, JsonObject? payload = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            return;
        }

        foreach (ModuleRuntimeSlot slot in slots.Values)
        {
            ModuleProcessHost? host = slot.Host;
            if (host is null || slot.State != ModuleLifecycleState.Running)
            {
                continue;
            }

            try
            {
                await host.PublishEventAsync(topic, payload, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                slot.AppendLog(new ModuleLogEntry(
                    DateTimeOffset.UtcNow,
                    "warn",
                    "host",
                    $"Failed to deliver event '{topic}': {ex.Message}"));
            }
        }
    }

    /// <summary>Triggers an immediate health check against a running module.</summary>
    public async Task<ModuleReportedStatus> CheckHealthAsync(string moduleId, CancellationToken ct = default)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        ModuleProcessHost? host = slot.Host;
        if (host is null || slot.State != ModuleLifecycleState.Running)
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ModuleNotRunning, $"Module '{moduleId}' is not running.");
        }

        return await host.CheckHealthAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Returns recent collected logs for an installed module.</summary>
    public IReadOnlyList<ModuleLogEntry> GetLogs(string moduleId, int? limit = null)
    {
        ModuleRuntimeSlot slot = RequireSlot(moduleId);
        IReadOnlyList<ModuleLogEntry> all = slot.GetLogs();
        if (limit is > 0 && all.Count > limit.Value)
        {
            return all.Skip(all.Count - limit.Value).ToList();
        }

        return all;
    }

    /// <summary>
    /// Auto-starts all modules persisted with <c>Enabled == true</c>.
    /// Failures in individual modules are isolated and recorded without failing host startup.
    /// </summary>
    public async Task StartEnabledModulesAsync(CancellationToken ct = default)
    {
        foreach (ModuleRuntimeSlot slot in slots.Values.OrderBy(s => s.Manifest.Id, StringComparer.Ordinal))
        {
            if (!slot.Record.Enabled)
            {
                continue;
            }

            try
            {
                await EnableAsync(slot.Manifest.Id, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                slot.AppendLog(new ModuleLogEntry(
                    DateTimeOffset.UtcNow,
                    "error",
                    "host",
                    $"Auto-start failed for '{slot.Manifest.Id}': {ex.Message}"));
            }
        }
    }

    /// <summary>Gracefully stops all running module processes without altering their persisted <c>Enabled</c> flags.</summary>
    public async Task StopAllAsync(CancellationToken ct = default)
    {
        foreach (ModuleRuntimeSlot slot in slots.Values)
        {
            await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await StopProcessHostUnlockedAsync(slot, ct).ConfigureAwait(false);
                if (slot.State == ModuleLifecycleState.Running)
                {
                    slot.State = ModuleLifecycleState.Stopped;
                }
            }
            finally
            {
                slot.Gate.Release();
            }
        }
    }

    private async Task StartProcessHostUnlockedAsync(ModuleRuntimeSlot slot, bool isAutoRestart, CancellationToken ct)
    {
        await StopProcessHostUnlockedAsync(slot, ct).ConfigureAwait(false);

        string dataDir = Path.Combine(moduleDataRoot, slot.Manifest.Id);
        var host = new ModuleProcessHost(
            slot.Manifest,
            slot.PackageDirectory,
            dataDir,
            options.HostVersion,
            this,
            options.HandshakeTimeout,
            options.GracefulStopTimeout,
            options.CommandTimeout);

        host.UnexpectedExit += (exitCode, reason) =>
        {
            _ = Task.Run(() => HandleUnexpectedExitAsync(slot, host, exitCode, reason));
        };

        await host.StartAsync(ct).ConfigureAwait(false);
        slot.Host = host;
        slot.GrantedCapabilities = host.NegotiatedCapabilities;
        slot.SubscribedEvents = host.SubscribedEvents;
        slot.RegisteredCommands = host.RegisteredCommands;
        slot.AppendLog(new ModuleLogEntry(
            DateTimeOffset.UtcNow,
            "info",
            "host",
            isAutoRestart
                ? $"Auto-restarted module '{slot.Manifest.Id}' (pid {host.ProcessId})."
                : $"Started module '{slot.Manifest.Id}' (pid {host.ProcessId})."));
    }

    private async Task StopProcessHostUnlockedAsync(ModuleRuntimeSlot slot, CancellationToken ct)
    {
        ModuleProcessHost? existing = slot.Host;
        slot.Host = null;
        slot.SubscribedEvents = [];
        slot.RegisteredCommands = [];
        if (existing is not null)
        {
            await existing.StopGracefullyAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task HandleUnexpectedExitAsync(ModuleRuntimeSlot slot, ModuleProcessHost exitedHost, int? exitCode, string reason)
    {
        if (managerCts.IsCancellationRequested)
        {
            return;
        }

        await slot.Gate.WaitAsync(managerCts.Token).ConfigureAwait(false);
        try
        {
            // Ignore stale exit callback if host was already replaced or intentionally stopped.
            if (!ReferenceEquals(slot.Host, exitedHost) || !slot.Record.Enabled)
            {
                return;
            }

            slot.Host = null;
            slot.SubscribedEvents = [];
            slot.RegisteredCommands = [];
            await exitedHost.DisposeAsync().ConfigureAwait(false);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            slot.PruneOldRestarts(now - options.CrashWindow);
            int attempt = slot.RecentRestartCount + 1;
            slot.RecordCrash(new ModuleCrashRecord(now, exitCode, reason, attempt));
            slot.LastError = reason;
            slot.AppendLog(new ModuleLogEntry(
                now,
                "error",
                "host",
                $"Module '{slot.Manifest.Id}' crashed (exitCode={exitCode?.ToString() ?? "unknown"}, attempt={attempt}/{options.MaxAutoRestarts})."));

            if (attempt > options.MaxAutoRestarts)
            {
                slot.State = ModuleLifecycleState.Crashed;
                slot.Record.Enabled = false;
                slot.LastError = $"Module crashed repeatedly and exceeded automatic restart limit ({options.MaxAutoRestarts}). Last exit code: {exitCode?.ToString() ?? "unknown"}.";
                slot.AppendLog(new ModuleLogEntry(DateTimeOffset.UtcNow, "error", "host", slot.LastError));
                SaveRegistry();
                return;
            }

            slot.AddRecentRestartTimestamp(now);
        }
        finally
        {
            slot.Gate.Release();
        }

        // Backoff outside the slot lock so Disable/Uninstall aren't blocked.
        try
        {
            if (options.RestartBackoff > TimeSpan.Zero)
            {
                await Task.Delay(options.RestartBackoff, managerCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await slot.Gate.WaitAsync(managerCts.Token).ConfigureAwait(false);
        try
        {
            if (!slot.Record.Enabled || slot.Host is not null || managerCts.IsCancellationRequested)
            {
                return;
            }

            // Re-check blacklist before auto-restart!
            ModuleBlacklistMatch blMatch = blacklistStore.Check(slot.Manifest.Id, slot.Manifest.Version);
            if (blMatch.IsBlacklisted)
            {
                slot.Record.Enabled = false;
                slot.State = ModuleLifecycleState.Disabled;
                slot.DisabledReason = blMatch.Entry?.Reason ?? "Blocked by local blacklist.";
                SaveRegistry();
                return;
            }

            try
            {
                await StartProcessHostUnlockedAsync(slot, isAutoRestart: true, managerCts.Token).ConfigureAwait(false);
                slot.State = ModuleLifecycleState.Running;
            }
            catch (Exception ex)
            {
                slot.LastError = $"Auto-restart failed: {ex.Message}";
                slot.AppendLog(new ModuleLogEntry(DateTimeOffset.UtcNow, "error", "host", slot.LastError));
                slot.RecordCrash(new ModuleCrashRecord(DateTimeOffset.UtcNow, null, slot.LastError, slot.RecentRestartCount));

                if (slot.RecentRestartCount >= options.MaxAutoRestarts)
                {
                    slot.State = ModuleLifecycleState.Crashed;
                    slot.Record.Enabled = false;
                    SaveRegistry();
                }
                else
                {
                    // Schedule another restart attempt via recursive exit path.
                    slot.State = ModuleLifecycleState.Crashed;
                }
            }
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private async Task HealthCheckLoopAsync()
    {
        using var timer = new PeriodicTimer(options.HealthCheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(managerCts.Token).ConfigureAwait(false))
            {
                foreach (ModuleRuntimeSlot slot in slots.Values)
                {
                    ModuleProcessHost? host = slot.Host;
                    if (host is null || slot.State != ModuleLifecycleState.Running)
                    {
                        continue;
                    }

                    try
                    {
                        await host.CheckHealthAsync(managerCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        slot.AppendLog(new ModuleLogEntry(
                            DateTimeOffset.UtcNow,
                            "warn",
                            "host",
                            $"Health check failed for '{slot.Manifest.Id}': {ex.Message}"));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    #region IModuleHostCallbacks

    void IModuleHostCallbacks.AppendLog(string moduleId, ModuleLogEntry entry)
    {
        if (slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot))
        {
            slot.AppendLog(entry);
        }
    }

    JsonObject IModuleHostCallbacks.ReadSettings(ModuleManifest manifest) =>
        settingsStore.LoadEffective(manifest);

    Task<JsonObject> IModuleHostCallbacks.WriteSettingsFromModuleAsync(ModuleManifest manifest, JsonObject patch, CancellationToken ct)
    {
        (JsonObject effective, _) = settingsStore.SavePatch(manifest, patch);
        return Task.FromResult(effective);
    }

    void IModuleHostCallbacks.RecordReportedStatus(string moduleId, ModuleReportedStatus status)
    {
        if (slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot))
        {
            slot.ReportedStatus = status;
        }
    }

    void IModuleHostCallbacks.UpdateSubscribedEvents(string moduleId, IReadOnlyList<string> topics)
    {
        if (slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot))
        {
            slot.SubscribedEvents = topics;
        }
    }

    void IModuleHostCallbacks.UpdateRegisteredCommands(string moduleId, IReadOnlyList<string> commandIds)
    {
        if (slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot))
        {
            slot.RegisteredCommands = commandIds;
        }
    }

    Task<ModuleEgressGrant> IModuleHostCallbacks.RequestNetworkEgressAsync(
        ModuleManifest manifest,
        ModuleEgressRequest request,
        CancellationToken ct) =>
        egressProvider.RequestEgressAsync(manifest, request, ct);

    #endregion

    private ModuleRuntimeSlot RequireSlot(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || !slots.TryGetValue(moduleId, out ModuleRuntimeSlot? slot))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ModuleNotFound,
                $"Module '{moduleId}' is not installed.");
        }

        return slot;
    }

    private ModuleInfoSnapshot BuildSnapshot(ModuleRuntimeSlot slot)
    {
        ModuleManifest m = slot.Manifest;
        ModuleBlacklistMatch bl = blacklistStore.Check(m.Id, m.Version);
        ModuleLifecycleState effectiveState = bl.IsBlacklisted && slot.State != ModuleLifecycleState.Running
            ? ModuleLifecycleState.Disabled
            : slot.State;
        string? disabledReason = bl.IsBlacklisted
            ? (bl.Entry?.Reason ?? slot.DisabledReason ?? "Blacklisted")
            : slot.DisabledReason;

        return new ModuleInfoSnapshot(
            Id: m.Id,
            Name: m.Name,
            NameKey: m.NameKey,
            Description: m.Description,
            DescriptionKey: m.DescriptionKey,
            Version: m.Version,
            Author: m.Author,
            TrustTier: slot.Record.TrustTier,
            SignatureKeyId: slot.Record.SignatureKeyId,
            MinHostApiVersion: m.MinHostApiVersion,
            ExecutionKind: m.Execution?.Kind ?? "",
            SupportedLayers: m.Execution?.GetEffectiveLayers() ?? [],
            State: effectiveState,
            Enabled: slot.Record.Enabled,
            InstalledAtUtc: slot.Record.InstalledAtUtc,
            DeclaredCapabilities: m.Capabilities.ToList(),
            GrantedCapabilities: slot.GrantedCapabilities.ToList(),
            DeclaredCommands: m.Contributions.Commands.ToList(),
            RegisteredCommands: slot.RegisteredCommands.ToList(),
            SubscribedEvents: slot.SubscribedEvents.ToList(),
            SettingsSchema: m.Contributions.Settings.ToList(),
            Settings: settingsStore.LoadEffective(m),
            I18n: m.I18n,
            NetworkEgress: m.NetworkEgress,
            ReportedStatus: slot.ReportedStatus,
            ProcessId: slot.Host?.ProcessId,
            RestartCount: slot.RecentRestartCount,
            MaxAutoRestarts: options.MaxAutoRestarts,
            LastError: slot.LastError,
            DisabledReason: disabledReason,
            CrashHistory: slot.GetCrashHistory(),
            RecentLogs: slot.GetLogs());
    }

    private void LoadPersistedRegistry()
    {
        lock (registryGate)
        {
            if (!File.Exists(registryPath))
            {
                return;
            }

            List<ModuleRegistryRecord>? records;
            try
            {
                records = JsonSerializer.Deserialize<List<ModuleRegistryRecord>>(
                    File.ReadAllText(registryPath, Encoding.UTF8),
                    RegistryJsonOptions);
            }
            catch
            {
                return;
            }

            if (records is null)
            {
                return;
            }

            foreach (ModuleRegistryRecord rec in records)
            {
                string pkgDir = GetInstalledModuleDirectory(rec.Id);
                if (!Directory.Exists(pkgDir))
                {
                    continue;
                }

                try
                {
                    ModuleManifest manifest = ModuleManifestParser.LoadFromDirectory(pkgDir);
                    var slot = new ModuleRuntimeSlot(manifest, rec, pkgDir, options.MaxLogEntriesPerModule)
                    {
                        State = rec.HasBeenEnabled ? ModuleLifecycleState.Stopped : ModuleLifecycleState.NotEnabled
                    };

                    ModuleBlacklistMatch bl = blacklistStore.Check(manifest.Id, manifest.Version);
                    if (bl.IsBlacklisted)
                    {
                        slot.State = ModuleLifecycleState.Disabled;
                        slot.DisabledReason = bl.Entry?.Reason ?? "Blacklisted";
                    }

                    slots[manifest.Id] = slot;
                }
                catch
                {
                    // Skip corrupted package directories without blocking host startup.
                }
            }
        }
    }

    private void SaveRegistry()
    {
        lock (registryGate)
        {
            List<ModuleRegistryRecord> records = slots.Values
                .OrderBy(s => s.Manifest.Id, StringComparer.Ordinal)
                .Select(s => s.Record)
                .ToList();

            string tmp = registryPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(records, RegistryJsonOptions), new UTF8Encoding(false));
            File.Move(tmp, registryPath, overwrite: true);
        }
    }

    private string GetInstalledModuleDirectory(string moduleId) =>
        Path.Combine(installedRoot, moduleId);

    private static void ExtractZipSafely(Stream zipStream, string destinationDir)
    {
        string destRoot = Path.GetFullPath(destinationDir);
        long totalBytes = 0;
        int entryCount = 0;

        try
        {
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                entryCount++;
                if (entryCount > ModuleConstants.MaxArchiveEntries)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.ArchiveInvalid,
                        $"Module archive exceeds maximum entry count ({ModuleConstants.MaxArchiveEntries}).");
                }

                string normalizedEntry = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(normalizedEntry) || normalizedEntry.EndsWith('/'))
                {
                    continue;
                }

                string targetPath = Path.GetFullPath(Path.Combine(destRoot, normalizedEntry));
                if (!targetPath.StartsWith(destRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.ArchiveInvalid,
                        $"Archive entry '{entry.FullName}' attempts path traversal outside package root.");
                }

                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                using Stream entryStream = entry.Open();
                using FileStream output = File.Create(targetPath);
                byte[] buffer = new byte[16384];
                int read;
                while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalBytes += read;
                    if (totalBytes > ModuleConstants.MaxPackageUncompressedBytes)
                    {
                        throw new ModuleFrameworkException(
                            ModuleErrorCodes.ArchiveInvalid,
                            $"Module archive exceeds maximum uncompressed size ({ModuleConstants.MaxPackageUncompressedBytes} bytes).");
                    }

                    output.Write(buffer, 0, read);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ArchiveInvalid,
                $"Invalid zip archive: {ex.Message}",
                ex);
        }
    }

    private static string ResolveExtractedPackageRoot(string stagingDir)
    {
        if (File.Exists(Path.Combine(stagingDir, ModuleConstants.ManifestFileName)))
        {
            return stagingDir;
        }

        // Support zip archives with a single top-level wrapper folder.
        string[] subDirs = Directory.GetDirectories(stagingDir);
        string[] topFiles = Directory.GetFiles(stagingDir);
        if (topFiles.Length == 0 && subDirs.Length == 1
            && File.Exists(Path.Combine(subDirs[0], ModuleConstants.ManifestFileName)))
        {
            return subDirs[0];
        }

        return stagingDir;
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, file);
            string dest = Path.Combine(targetDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, dest, overwrite: true);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        managerCts.Cancel();
        if (healthCheckLoopTask is not null)
        {
            try
            {
                await healthCheckLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancellation.
            }
        }

        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
        managerCts.Dispose();
    }

    private sealed class ModuleRuntimeSlot
    {
        private readonly object telemetryGate = new();
        private readonly int maxLogs;
        private readonly Queue<ModuleLogEntry> logs = new();
        private readonly List<ModuleCrashRecord> crashes = [];
        private readonly List<DateTimeOffset> recentRestartTimestamps = [];

        public ModuleRuntimeSlot(ModuleManifest manifest, ModuleRegistryRecord record, string packageDirectory, int maxLogs)
        {
            Manifest = manifest;
            Record = record;
            PackageDirectory = packageDirectory;
            this.maxLogs = Math.Max(10, maxLogs);
        }

        public SemaphoreSlim Gate { get; } = new(1, 1);
        public ModuleManifest Manifest { get; }
        public ModuleRegistryRecord Record { get; }
        public string PackageDirectory { get; }
        public ModuleProcessHost? Host { get; set; }
        public ModuleLifecycleState State { get; set; }
        public IReadOnlyList<string> GrantedCapabilities { get; set; } = [];
        public IReadOnlyList<string> SubscribedEvents { get; set; } = [];
        public IReadOnlyList<string> RegisteredCommands { get; set; } = [];
        public ModuleReportedStatus? ReportedStatus { get; set; }
        public string? LastError { get; set; }
        public string? DisabledReason { get; set; }

        public int RecentRestartCount
        {
            get
            {
                lock (telemetryGate)
                {
                    return recentRestartTimestamps.Count;
                }
            }
        }

        public void AppendLog(ModuleLogEntry entry)
        {
            lock (telemetryGate)
            {
                logs.Enqueue(entry);
                while (logs.Count > maxLogs)
                {
                    logs.Dequeue();
                }
            }
        }

        public IReadOnlyList<ModuleLogEntry> GetLogs()
        {
            lock (telemetryGate)
            {
                return logs.ToList();
            }
        }

        public void RecordCrash(ModuleCrashRecord record)
        {
            lock (telemetryGate)
            {
                crashes.Add(record);
                if (crashes.Count > 20)
                {
                    crashes.RemoveAt(0);
                }
            }
        }

        public IReadOnlyList<ModuleCrashRecord> GetCrashHistory()
        {
            lock (telemetryGate)
            {
                return crashes.ToList();
            }
        }

        public void AddRecentRestartTimestamp(DateTimeOffset ts)
        {
            lock (telemetryGate)
            {
                recentRestartTimestamps.Add(ts);
            }
        }

        public void PruneOldRestarts(DateTimeOffset cutoff)
        {
            lock (telemetryGate)
            {
                recentRestartTimestamps.RemoveAll(ts => ts < cutoff);
            }
        }

        public void ClearRecentRestartWindow()
        {
            lock (telemetryGate)
            {
                recentRestartTimestamps.Clear();
            }
        }
    }
}
