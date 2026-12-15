using System.Security.Cryptography;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Transfer;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using PicHarbor.Server.Vault;

namespace PicHarbor.Server.WatchFolder;

public sealed record WatchFolderImportItem(
    string SourcePath,
    string FileName,
    string Status,
    string? DestRelativePath = null,
    string? Error = null);

public sealed record WatchFolderImportResult(
    IReadOnlyList<WatchFolderImportItem> Added,
    IReadOnlyList<WatchFolderImportItem> Duplicates,
    IReadOnlyList<WatchFolderImportItem> Failed);

/// <summary>
/// Imports media from the configured Watch Folder (or API ingest uploads) into the archive's
/// virtual <c>Inbox</c> device folder using the exact same EXIF extraction, date-folder organizer,
/// SHA-256 global deduplication, and <see cref="TransferJournal"/> pipeline as phone backups.
/// </summary>
public sealed class WatchFolderImporter
{
    public const string VirtualDeviceUdid = "inbox:watch-folder";
    public const string VirtualDeviceFolder = "Inbox";
    public const string ProcessedSubfolderName = "_processed";

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tif", ".tiff",
        ".heic", ".heif", ".dng", ".raw", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2",
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".3gp", ".mts", ".m2ts", ".webm",
        ".aae"
    };

    public static bool IsSupportedMediaFile(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path));

    public static async Task<WatchFolderImportResult> ImportDirectoryAsync(
        string watchFolderPath,
        string archiveRoot,
        string organizeScheme = "month",
        string subdirMode = "flatten",
        string sourcePolicy = "delete",
        int stabilityDelayMs = 350,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(watchFolderPath) || !Directory.Exists(watchFolderPath))
        {
            return new WatchFolderImportResult([], [], []);
        }

        string fullWatchRoot = Path.GetFullPath(watchFolderPath);
        string processedDir = Path.Combine(fullWatchRoot, ProcessedSubfolderName);
        var candidates = new List<string>();
        foreach (string file in Directory.EnumerateFiles(fullWatchRoot, "*", SearchOption.AllDirectories))
        {
            if (file.StartsWith(processedDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsSupportedMediaFile(file))
            {
                candidates.Add(file);
            }
        }

        return await ImportFilesAsync(
            candidates,
            fullWatchRoot,
            archiveRoot,
            organizeScheme,
            subdirMode,
            sourcePolicy,
            stabilityDelayMs,
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<WatchFolderImportResult> ImportFilesAsync(
        IReadOnlyList<string> sourceFiles,
        string watchFolderRoot,
        string archiveRoot,
        string organizeScheme = "month",
        string subdirMode = "flatten",
        string sourcePolicy = "delete",
        int stabilityDelayMs = 0,
        CancellationToken cancellationToken = default)
    {
        var added = new List<WatchFolderImportItem>();
        var duplicates = new List<WatchFolderImportItem>();
        var failed = new List<WatchFolderImportItem>();

        if (sourceFiles.Count == 0 || string.IsNullOrWhiteSpace(archiveRoot))
        {
            return new WatchFolderImportResult(added, duplicates, failed);
        }

        string destination = Path.GetFullPath(archiveRoot);
        Directory.CreateDirectory(destination);

        bool mirrorSubdirs = string.Equals(subdirMode, "mirror", StringComparison.OrdinalIgnoreCase);
        string normalizedPolicy = (sourcePolicy ?? "delete").Trim().ToLowerInvariant();
        OrganizeScheme requestedScheme = OrganizeSchemes.Parse(string.IsNullOrWhiteSpace(organizeScheme) ? "month" : organizeScheme);

        var metadataExtractor = new ExifMetadataExtractor();
        var organizer = new DateFolderOrganizer();

        using TransferJournal journal = TransferJournal.Open(destination);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        journal.BindDevice(VirtualDeviceUdid);
        string registeredName = journal.RegisterOrUpdateDevice(
            VirtualDeviceUdid,
            VirtualDeviceFolder,
            VirtualDeviceFolder,
            null,
            "Inbox",
            startedAt);

        OrganizeScheme effectiveScheme = journal.GetOrganizeScheme() ?? requestedScheme;
        if (journal.GetOrganizeScheme() is null)
        {
            journal.SetOrganizeScheme(effectiveScheme);
        }

        HashSet<string> usedDestPaths = new(journal.GetUsedDestPaths(), StringComparer.OrdinalIgnoreCase);
        long sessionId = journal.BeginBackupSession(VirtualDeviceUdid, registeredName, VirtualDeviceFolder, startedAt);
        long copiedBytes = 0;

        foreach (string srcPath in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileName = Path.GetFileName(srcPath);
            if (!File.Exists(srcPath))
            {
                failed.Add(new WatchFolderImportItem(srcPath, fileName, "failed", Error: "Source file not found."));
                continue;
            }

            if (stabilityDelayMs > 0)
            {
                bool stable = await WaitForStableFileAsync(srcPath, stabilityDelayMs, cancellationToken).ConfigureAwait(false);
                if (!stable)
                {
                    // File is still being written; skip for next pass without failing.
                    continue;
                }
            }

            try
            {
                var fi = new FileInfo(srcPath);
                long fileSize = fi.Length;
                string sha256 = await ComputeSha256Async(srcPath, cancellationToken).ConfigureAwait(false);

                if (journal.HasCompletedHash(sha256, destination))
                {
                    duplicates.Add(new WatchFolderImportItem(srcPath, fileName, "duplicate"));
                    ApplySourcePolicy(srcPath, watchFolderRoot, normalizedPolicy);
                    continue;
                }

                string relToWatch = !string.IsNullOrWhiteSpace(watchFolderRoot)
                    ? Path.GetRelativePath(watchFolderRoot, srcPath)
                    : fileName;
                string virtualSourcePath = $"/{VirtualDeviceFolder}/{relToWatch.Replace('\\', '/')}";
                var remoteFile = new RemoteFile(virtualSourcePath, fileSize, fi.LastWriteTimeUtc);
                journal.EnsurePending(remoteFile);

                MediaMetadata meta = metadataExtractor.Extract(srcPath);
                DateTimeOffset effectiveDate = meta.DateTimeOriginal.HasValue
                    ? new DateTimeOffset(DateTime.SpecifyKind(meta.DateTimeOriginal.Value, DateTimeKind.Utc))
                    : new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);

                string subdirPrefix = VirtualDeviceFolder;
                if (mirrorSubdirs)
                {
                    string? relParent = Path.GetDirectoryName(relToWatch);
                    if (!string.IsNullOrWhiteSpace(relParent) && relParent != ".")
                    {
                        subdirPrefix = Path.Combine(VirtualDeviceFolder, relParent);
                    }
                }

                string organizedRel = organizer.GetRelativeDestination(remoteFile, meta, effectiveScheme, deviceSubfolder: subdirPrefix);
                string targetDirRel = Path.GetDirectoryName(organizedRel) ?? subdirPrefix;
                string relDestPath = ResolveUniqueRelativePath(targetDirRel, fileName, destination, usedDestPaths);
                string fullDestPath = Path.Combine(destination, relDestPath);
                string? destParent = Path.GetDirectoryName(fullDestPath);
                if (!string.IsNullOrEmpty(destParent))
                {
                    Directory.CreateDirectory(destParent);
                }

                File.Copy(srcPath, fullDestPath, overwrite: false);
                try
                {
                    File.SetLastWriteTimeUtc(fullDestPath, effectiveDate.UtcDateTime);
                }
                catch
                {
                    // Best-effort timestamp alignment.
                }

                string normalizedRel = relDestPath.Replace('\\', '/');
                usedDestPaths.Add(normalizedRel);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                journal.MarkDone(virtualSourcePath, fileSize, normalizedRel, meta, now, sha256);
                journal.RecordHistoryItem(sessionId, virtualSourcePath, normalizedRel, fileSize, now, MediaTypeClassifier.Classify(normalizedRel).ToString());
                copiedBytes += fileSize;

                ApplySourcePolicy(srcPath, watchFolderRoot, normalizedPolicy);
                added.Add(new WatchFolderImportItem(srcPath, fileName, "added", normalizedRel));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(new WatchFolderImportItem(srcPath, fileName, "failed", Error: ex.Message));
            }
        }

        journal.CompleteBackupSession(
            sessionId,
            added.Count,
            copiedBytes,
            failed.Count == 0 ? "Completed" : (added.Count > 0 ? "Partial" : "Failed"),
            failed.Count > 0 ? $"{failed.Count} file(s) failed" : null,
            DateTimeOffset.UtcNow);

        return new WatchFolderImportResult(added, duplicates, failed);
    }

    private static async Task<bool> WaitForStableFileAsync(string path, int delayMs, CancellationToken ct)
    {
        try
        {
            long len1 = new FileInfo(path).Length;
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
            if (!File.Exists(path)) return false;
            long len2 = new FileInfo(path).Length;
            if (len1 != len2) return false;
            using FileStream fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string ResolveUniqueRelativePath(
        string relDir,
        string fileName,
        string destinationRoot,
        HashSet<string> usedDestPaths)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 0; i < 10_000; i++)
        {
            string candidateName = i == 0 ? fileName : $"{stem}_{i}{ext}";
            string rel = Path.Combine(relDir, candidateName).Replace('\\', '/');
            if (!usedDestPaths.Contains(rel) && !File.Exists(Path.Combine(destinationRoot, rel)))
            {
                return rel;
            }
        }

        return Path.Combine(relDir, $"{stem}_{Guid.NewGuid():N}{ext}").Replace('\\', '/');
    }

    private static void ApplySourcePolicy(string srcPath, string watchFolderRoot, string policy)
    {
        try
        {
            if (policy == "keep")
            {
                return;
            }

            if (policy == "move" && !string.IsNullOrWhiteSpace(watchFolderRoot))
            {
                string rel = Path.GetRelativePath(watchFolderRoot, srcPath);
                string target = Path.Combine(watchFolderRoot, ProcessedSubfolderName, rel);
                string? parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                File.Move(srcPath, target, overwrite: true);
                return;
            }

            // Default: "delete"
            if (File.Exists(srcPath))
            {
                File.Delete(srcPath);
            }
        }
        catch
        {
            // Best-effort source cleanup; never fail an already-imported file.
        }
    }
}

/// <summary>
/// Watches the configured Watch Folder via <see cref="FileSystemWatcher"/> plus a 30-second periodic
/// fallback scan, importing stable media into the primary unlocked archive.
/// </summary>
public sealed class WatchFolderBackgroundService(
    ServerSettingsStore settingsStore,
    LibraryRootRegistry registry,
    IVaultBridge vault,
    TaskProgressHub hub) : BackgroundService
{
    private FileSystemWatcher? watcher;
    private string watchedPath = "";
    private volatile bool dirty;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        int tick = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            tick++;
            try
            {
                PersistedServerSettings snap = settingsStore.Snapshot();
                ServerOnlySettings serverOnly = snap.ServerOnly ?? new ServerOnlySettings();
                SyncWatcher(serverOnly.WatchFolderEnabled, serverOnly.WatchFolderPath);

                if (!serverOnly.WatchFolderEnabled || string.IsNullOrWhiteSpace(serverOnly.WatchFolderPath))
                {
                    continue;
                }

                // Run on dirty signal or every 2nd tick (30s fallback scan).
                if (!dirty && tick % 2 != 0)
                {
                    continue;
                }

                dirty = false;
                LibraryRoot? primary = registry.All.FirstOrDefault(r => r.IsPrimary && !r.IsInaccessible)
                    ?? registry.All.FirstOrDefault(r => !r.IsInaccessible);
                if (primary is null)
                {
                    continue;
                }

                VaultBridgeStatus vaultSt = await vault.QueryStatusAsync(stoppingToken).ConfigureAwait(false);
                if (vaultSt.HasPassword && !vaultSt.IsUnlocked)
                {
                    continue;
                }

                WatchFolderImportResult res = await WatchFolderImporter.ImportDirectoryAsync(
                    serverOnly.WatchFolderPath,
                    primary.RootPath,
                    snap.Preferences?.OrganizeScheme ?? "month",
                    serverOnly.WatchFolderSubdirMode,
                    serverOnly.WatchFolderSourcePolicy,
                    stabilityDelayMs: 350,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                if (res.Added.Count > 0 || res.Failed.Count > 0)
                {
                    hub.Publish(new TaskProgressEvent(
                        Type: "watchfolder.imported",
                        Timestamp: DateTimeOffset.UtcNow,
                        TaskId: "watch-folder",
                        Kind: default,
                        State: res.Failed.Count == 0 ? ServerTaskState.Completed : ServerTaskState.Failed,
                        PlannedCount: res.Added.Count + res.Duplicates.Count + res.Failed.Count,
                        CompletedCount: res.Added.Count + res.Duplicates.Count,
                        CopiedCount: res.Added.Count,
                        SkippedCount: res.Duplicates.Count,
                        FailedCount: res.Failed.Count,
                        TotalBytes: 0,
                        BytesTransferred: 0,
                        CurrentItem: null,
                        ErrorCode: null,
                        ErrorMessage: res.Failed.Count > 0 ? $"{res.Failed.Count} failed" : null));
                }
            }
            catch when (!stoppingToken.IsCancellationRequested)
            {
                // Best-effort background watcher.
            }
        }
    }

    private void SyncWatcher(bool enabled, string? path)
    {
        string target = enabled && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path)
            ? Path.GetFullPath(path)
            : "";

        if (string.Equals(target, watchedPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        watcher?.Dispose();
        watcher = null;
        watchedPath = target;

        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        try
        {
            var fsw = new FileSystemWatcher(target)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                EnableRaisingEvents = true
            };
            fsw.Created += (_, _) => dirty = true;
            fsw.Changed += (_, _) => dirty = true;
            fsw.Renamed += (_, _) => dirty = true;
            watcher = fsw;
            dirty = true;
        }
        catch
        {
            // Fallback periodic scan still runs.
        }
    }

    public override void Dispose()
    {
        watcher?.Dispose();
        base.Dispose();
    }
}
