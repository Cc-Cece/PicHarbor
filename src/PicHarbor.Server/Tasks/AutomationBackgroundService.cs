using System.Collections.Concurrent;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Vault;
using PicHarbor.Server.WatchFolder;

namespace PicHarbor.Server.Tasks;

/// <summary>
/// Handles Server-only automation:
/// 1) Per-device Auto-Backup (10-minute minimum throttle per device, runs only when archive is unlocked).
/// 2) Scheduled Google Photos Sync (daily fixed HH:mm or interval hours, reuses sync settings, auto-retries once on failure).
/// </summary>
public sealed class AutomationBackgroundService(
    ServerSettingsStore settingsStore,
    LibraryRootRegistry registry,
    IVaultBridge vault,
    ServerTaskManager taskManager,
    GooglePhotosCredentialStore googleCreds) : BackgroundService
{
    public static readonly TimeSpan AutoBackupThrottle = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, DateTimeOffset> lastAutoBackupByDevice = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? lastScheduledGoogleSyncRunUtc;
    private DateOnly? lastDailySyncDate;
    private string? activeScheduledGoogleTaskId;
    private bool retriedCurrentScheduledTask;

    public bool TryMarkAutoBackupTriggered(string deviceKey, DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        if (lastAutoBackupByDevice.TryGetValue(deviceKey, out DateTimeOffset last)
            && now - last < AutoBackupThrottle)
        {
            return false;
        }

        lastAutoBackupByDevice[deviceKey] = now;
        return true;
    }

    public bool IsAutoBackupEnabledForDevice(string deviceKey)
    {
        ServerOnlySettings s = settingsStore.Snapshot().ServerOnly ?? new ServerOnlySettings();
        return s.AutoBackupEnabledByDevice is not null
            && s.AutoBackupEnabledByDevice.TryGetValue(deviceKey, out bool enabled)
            && enabled;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                PersistedServerSettings snap = settingsStore.Snapshot();
                ServerOnlySettings serverOnly = snap.ServerOnly ?? new ServerOnlySettings();
                VaultBridgeStatus vaultSt = await vault.QueryStatusAsync(stoppingToken).ConfigureAwait(false);
                if (vaultSt.HasPassword && !vaultSt.IsUnlocked)
                {
                    continue;
                }

                await CheckAutoBackupInboxAsync(snap, serverOnly, stoppingToken).ConfigureAwait(false);
                CheckScheduledGoogleSync(snap, serverOnly);
            }
            catch when (!stoppingToken.IsCancellationRequested)
            {
                // Best-effort automation scheduler.
            }
        }
    }

    private async Task CheckAutoBackupInboxAsync(
        PersistedServerSettings snap,
        ServerOnlySettings serverOnly,
        CancellationToken ct)
    {
        if (!IsAutoBackupEnabledForDevice("inbox")
            || !serverOnly.WatchFolderEnabled
            || string.IsNullOrWhiteSpace(serverOnly.WatchFolderPath))
        {
            return;
        }

        if (!TryMarkAutoBackupTriggered("inbox"))
        {
            return;
        }

        LibraryRoot? primary = registry.All.FirstOrDefault(r => r.IsPrimary && !r.IsInaccessible)
            ?? registry.All.FirstOrDefault(r => !r.IsInaccessible);
        if (primary is null)
        {
            return;
        }

        await WatchFolderImporter.ImportDirectoryAsync(
            serverOnly.WatchFolderPath,
            primary.RootPath,
            snap.Preferences?.OrganizeScheme ?? "month",
            serverOnly.WatchFolderSubdirMode,
            serverOnly.WatchFolderSourcePolicy,
            stabilityDelayMs: 350,
            cancellationToken: ct).ConfigureAwait(false);
    }

    private void CheckScheduledGoogleSync(PersistedServerSettings snap, ServerOnlySettings serverOnly)
    {
        // Check if previous scheduled task failed and needs its 1x automatic retry.
        if (!string.IsNullOrWhiteSpace(activeScheduledGoogleTaskId))
        {
            ServerTaskStatus? tracked = taskManager.GetTask(activeScheduledGoogleTaskId);
            if (tracked is not null)
            {
                if (tracked.State is ServerTaskState.Running or ServerTaskState.Queued or ServerTaskState.Paused)
                {
                    return;
                }

                if (tracked.State == ServerTaskState.Failed && !retriedCurrentScheduledTask)
                {
                    retriedCurrentScheduledTask = true;
                    TaskOperationResult retryRes = StartGoogleSyncTask(snap);
                    activeScheduledGoogleTaskId = retryRes.Succeeded ? retryRes.Task?.TaskId : null;
                    return;
                }

                activeScheduledGoogleTaskId = null;
                retriedCurrentScheduledTask = false;
            }
            else
            {
                activeScheduledGoogleTaskId = null;
                retriedCurrentScheduledTask = false;
            }
        }

        if (!serverOnly.ScheduledGoogleSyncEnabled)
        {
            return;
        }

        DateTimeOffset nowLocal = DateTimeOffset.Now;
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        bool shouldRun = false;

        if (string.Equals(serverOnly.ScheduledGoogleSyncMode, "interval", StringComparison.OrdinalIgnoreCase))
        {
            int hours = Math.Clamp(serverOnly.ScheduledGoogleSyncIntervalHours, 1, 720);
            if (lastScheduledGoogleSyncRunUtc is null || nowUtc - lastScheduledGoogleSyncRunUtc.Value >= TimeSpan.FromHours(hours))
            {
                shouldRun = true;
            }
        }
        else
        {
            if (TimeOnly.TryParse(serverOnly.ScheduledGoogleSyncDailyTime, out TimeOnly targetTime))
            {
                DateOnly today = DateOnly.FromDateTime(nowLocal.DateTime);
                TimeOnly currentTime = TimeOnly.FromDateTime(nowLocal.DateTime);
                if (lastDailySyncDate != today && currentTime >= targetTime)
                {
                    shouldRun = true;
                    lastDailySyncDate = today;
                }
            }
        }

        if (!shouldRun)
        {
            return;
        }

        TaskOperationResult started = StartGoogleSyncTask(snap);
        if (started.Succeeded && started.Task is not null)
        {
            lastScheduledGoogleSyncRunUtc = nowUtc;
            activeScheduledGoogleTaskId = started.Task.TaskId;
            retriedCurrentScheduledTask = false;
        }
    }

    public TaskOperationResult StartGoogleSyncTask(PersistedServerSettings snap)
    {
        string? authData = googleCreds.GetSnapshot().AuthData;
        if (string.IsNullOrWhiteSpace(authData))
        {
            return new TaskOperationResult(false, StatusCodes.Status400BadRequest, "GOOGLE_AUTH_FAILED", "Google Photos account is not authorized.");
        }

        ServerPreferences prefs = snap.Preferences ?? new ServerPreferences();
        bool unlimited = string.Equals(prefs.GooglePhotosQuality, "unlimited", StringComparison.OrdinalIgnoreCase);
        bool storageSaver = string.Equals(prefs.GooglePhotosQuality, "storageSaver", StringComparison.OrdinalIgnoreCase);

        return taskManager.StartGooglePhotosSync(new StartGooglePhotosSyncRequest(
            LibraryId: snap.PrimaryRootId,
            AuthData: authData,
            Proxy: snap.GooglePhotosProxy,
            Threads: Math.Clamp(prefs.GooglePhotosThreads, 1, 6),
            TimeoutSeconds: Math.Clamp(prefs.GooglePhotosTimeoutSeconds, 15, 300),
            UnlimitedQuality: unlimited,
            StorageSaver: storageSaver,
            SkipExistingFilenames: prefs.GooglePhotosSkipExistingFilenames,
            ScopeMode: "all"));
    }
}
