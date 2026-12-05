using System.Diagnostics;
using System.Globalization;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;

namespace PicHarbor.Core.iPhone;

/// <summary>
/// Engine responsible for incrementally preparing and exporting media files from a PicHarbor PC archive
/// to the dedicated Apple Sync folder for Apple Devices for Windows synchronization.
/// </summary>
public static class IPhoneSyncEngine
{
    private const string PhotoCacheFolderName = "iPod Photo Cache";

    /// <summary>
    /// Executes the two-stage stage-1 preparation:增量整理并准备专有同步文件夹。
    /// </summary>
    /// <param name="pcDestinationRoot">Root directory of the PC archive containing get-and-see.db.</param>
    /// <param name="config">Export configuration parameters.</param>
    /// <param name="progress">Optional progress reporter.</param>
    /// <param name="onLog">Optional log message callback.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="pauseGate">Optional cooperative pause at file boundaries.</param>
    /// <returns>Summary of export results.</returns>
    public static async Task<IPhoneSyncResult> ExportAsync(
        string pcDestinationRoot,
        IPhoneExportConfig config,
        IProgress<ProgressSnapshot>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default,
        TransferPauseGate? pauseGate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pcDestinationRoot);
        ArgumentNullException.ThrowIfNull(config);

        var stopwatch = Stopwatch.StartNew();

        // 1. Open database and read manifest
        using var journal = TransferJournal.Open(pcDestinationRoot);
        var fullManifest = PicHarbor.Core.Search.ArchiveRepository.ReadLibraryManifest(pcDestinationRoot);
        var deviceRef = new IPhoneDeviceRef(config.DeviceUdid, config.DeviceModel);

        // Load manual selections from database if ScopeMode is ManualSelection and set is null
        if (config.ScopeMode == IPhoneRestoreScopeMode.ManualSelection && config.ManualSelectedPaths is null)
        {
            config.ManualSelectedPaths = journal.GetManualSelections(deviceRef);
        }

        var manifest = fullManifest.Where(config.IsEntryIncluded).ToList();

        // 2. Resolve effective export root folder (.AppleSync/<DeviceModel>/ or custom)
        string exportRoot = config.GetEffectiveExportPath(pcDestinationRoot);
        Directory.CreateDirectory(exportRoot);

        onLog?.Invoke($"[iPhoneSync] Effective export folder: {exportRoot}");
        onLog?.Invoke($"[iPhoneSync] ScopeMode: {config.ScopeMode}, AlbumMode: {config.AlbumMode}");
        onLog?.Invoke($"[iPhoneSync] Filtered {manifest.Count} / {fullManifest.Count} archive items for export.");

        // 3. Resolve target relative paths for all manifest items (handling Live Photo pairing HEIC+MOV)
        var plannedExports = PlanTargetPaths(manifest, config.AlbumMode);

        int totalArchived = manifest.Count;
        int copiedCount = 0;
        int skippedCount = 0;
        int deletedCount = 0;
        int failedCount = 0;
        long totalCopiedBytes = 0;
        long totalPlannedBytes = manifest.Sum(m => m.SizeBytes);
        long processedBytes = 0;

        // 4. Incremental Copy Phase using Current Target Equivalence
        for (int i = 0; i < manifest.Count; i++)
        {
            if (pauseGate is not null) await pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var entry = manifest[i];
            if (!PicHarbor.Core.Storage.MediaFileGuard.TryVerify(entry, pcDestinationRoot, out string sourceAbsPath, cancellationToken))
            { onLog?.Invoke($"[iPhoneSync] Source unavailable or changed: {entry.DestPath}"); failedCount++; continue; }
            string targetRelPath = plannedExports[entry.SelectionKey];
            string targetAbsPath = PicHarbor.Core.Storage.ArchivePathResolver.Resolve(exportRoot, targetRelPath);

            var sourceFileInfo = new FileInfo(LongPath.ToExtended(sourceAbsPath));
            if (!sourceFileInfo.Exists)
            {
                onLog?.Invoke($"[iPhoneSync] ⚠️ Source file missing: {entry.DestPath}");
                failedCount++;
                continue;
            }

            var equivResult = FileEquivalenceResolver.ResolveLocalFile(sourceAbsPath, targetAbsPath);
            bool isUpToDate = equivResult == FileEquivalenceResult.Equivalent;

            if (isUpToDate)
            {
                skippedCount++;
                processedBytes += sourceFileInfo.Length;

                // Ensure DB has export record
                journal.UpsertIPhoneExportedFile(new IPhoneExportedFileRecord(
                    entry.SelectionKey,
                    targetRelPath,
                    config.DeviceModel,
                    DateTimeOffset.UtcNow,
                    sourceFileInfo.Length,
                    Udid: config.DeviceUdid));
            }
            else
            {
                try
                {
                    string? parentDir = Path.GetDirectoryName(targetAbsPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    File.Copy(sourceAbsPath, targetAbsPath, overwrite: true);
                    File.SetLastWriteTimeUtc(targetAbsPath, sourceFileInfo.LastWriteTimeUtc);
                    if (sourceFileInfo.CreationTimeUtc > DateTime.MinValue)
                    {
                        try
                        {
                            File.SetCreationTimeUtc(targetAbsPath, sourceFileInfo.CreationTimeUtc);
                        }
                        catch
                        {
                            // Creation time setting can fail on some filesystems, non-fatal
                        }
                    }

                    copiedCount++;
                    totalCopiedBytes += sourceFileInfo.Length;
                    processedBytes += sourceFileInfo.Length;

                    journal.UpsertIPhoneExportedFile(new IPhoneExportedFileRecord(
                        entry.SelectionKey,
                        targetRelPath,
                        config.DeviceModel,
                        DateTimeOffset.UtcNow,
                        sourceFileInfo.Length,
                        Udid: config.DeviceUdid));

                    onLog?.Invoke($"[iPhoneSync] Copied: {targetRelPath}");
                }
                catch (Exception ex)
                {
                    onLog?.Invoke($"[iPhoneSync] ❌ Failed to copy {entry.DestPath}: {ex.Message}");
                    failedCount++;
                }
            }

            // Report progress snapshot
            if (progress is not null)
            {
                double elapsedSec = stopwatch.Elapsed.TotalSeconds;
                double speed = elapsedSec > 0 ? totalCopiedBytes / elapsedSec : 0;
                progress.Report(new ProgressSnapshot(
                    totalArchived,
                    copiedCount,
                    skippedCount,
                    failedCount,
                    totalPlannedBytes,
                    processedBytes,
                    speed,
                    speed,
                    null,
                    Path.GetFileName(targetRelPath),
                    sourceFileInfo.Length,
                    sourceFileInfo.Length));
            }

            // Allow async yield periodically
            if (i % 20 == 0)
            {
                await Task.Yield();
            }
        }

        // 6. Record device sync history
        if (pauseGate is not null) await pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        journal.UpsertIPhoneDevice(deviceRef, exportRoot, DateTimeOffset.UtcNow, config.DeviceModel);

        stopwatch.Stop();
        onLog?.Invoke($"[iPhoneSync] Finished in {stopwatch.Elapsed:mm\\:ss}. Copied: {copiedCount}, Skipped: {skippedCount}, Deleted: {deletedCount}, Failed: {failedCount}");

        return new IPhoneSyncResult(
            totalArchived,
            copiedCount,
            skippedCount,
            deletedCount,
            failedCount,
            totalCopiedBytes,
            stopwatch.Elapsed)
        {
            ExportedFolder = exportRoot
        };
    }

    /// <summary>
    /// Checks whether the given relative path is inside the protected <c>iPod Photo Cache</c> folder.
    /// </summary>
    public static bool IsPhotoCachePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;

        string[] parts = relativePath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => p.Equals(PhotoCacheFolderName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Computes target relative paths for each manifest entry, guaranteeing Live Photo pairs (HEIC + MOV)
    /// share the exact same subfolder.
    /// </summary>
    private static Dictionary<string, string> PlanTargetPaths(IReadOnlyList<ManifestEntry> manifest, IPhoneAlbumMode albumMode)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var images = manifest.Where(m => Path.GetExtension(m.DestPath).ToLowerInvariant() is ".heic" or ".heif" or ".jpg" or ".jpeg" or ".png")
            .Where(m => m.MediaId is not null).ToDictionary(m => m.MediaId!);
        ManifestEntry Anchor(ManifestEntry entry) => entry.RelatedMediaIds.Where(images.ContainsKey).Select(id => images[id])
            .Concat(images.ContainsKey(entry.MediaId ?? "") ? [entry] : []).OrderBy(m => m.SelectionKey, StringComparer.Ordinal).FirstOrDefault() ?? entry;
        string FileName(ManifestEntry entry) => Path.GetFileNameWithoutExtension(Anchor(entry).DestPath) + Path.GetExtension(entry.DestPath);

        if (albumMode == IPhoneAlbumMode.Flat)
        {
            foreach (var entry in manifest)
            {
                result[entry.SelectionKey] = FileName(entry);
            }
            return new(PicHarbor.Core.Storage.MediaExportPaths.Build(manifest, m => result[m.SelectionKey]), StringComparer.OrdinalIgnoreCase);
        }

        // YearMonth Mode: Group by directory and base filename for Live Photo pairing
        // First pass: resolve capture dates for all entries
        var captureFolderMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in manifest)
        {
            string fileName = FileName(entry);
            string folder = Path.GetDirectoryName(entry.DestPath) ?? string.Empty;
            string baseName = Path.GetFileNameWithoutExtension(fileName);
            string key = (entry.ArchiveRoot ?? "") + "|" + Path.Combine(folder, baseName);

            DateTimeOffset? dt = ParseCaptureDate(entry);
            string yearMonth = dt.HasValue ? dt.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "UnknownDate";

            // Prefer image capture date over video capture date for Live Photo pairs
            string ext = Path.GetExtension(fileName).ToUpperInvariant();
            bool isImage = ext is ".HEIC" or ".JPG" or ".JPEG" or ".PNG" or ".DNG";

            if (!captureFolderMap.ContainsKey(key) || isImage)
            {
                captureFolderMap[key] = yearMonth;
            }
        }

        foreach (var entry in manifest)
        {
            string fileName = FileName(entry);
            string folder = Path.GetDirectoryName(entry.DestPath) ?? string.Empty;
            string baseName = Path.GetFileNameWithoutExtension(fileName);
            string key = (entry.ArchiveRoot ?? "") + "|" + Path.Combine(folder, baseName);

            var anchorDate = ParseCaptureDate(Anchor(entry));
            string yearMonth = anchorDate.HasValue ? anchorDate.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture) : captureFolderMap.TryGetValue(key, out var ym) ? ym : "UnknownDate";
            result[entry.SelectionKey] = Path.Combine(yearMonth, fileName).Replace('\\', '/');
        }

        return new(PicHarbor.Core.Storage.MediaExportPaths.Build(manifest, m => result[m.SelectionKey]), StringComparer.OrdinalIgnoreCase);
    }

    private static DateTimeOffset? ParseCaptureDate(ManifestEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.ExifDateTimeOriginalIso) &&
            DateTimeOffset.TryParse(entry.ExifDateTimeOriginalIso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exifDt))
        {
            return exifDt;
        }

        if (!string.IsNullOrEmpty(entry.SourceMtimeIso) &&
            DateTimeOffset.TryParse(entry.SourceMtimeIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var mtimeDt))
        {
            return mtimeDt;
        }

        return null;
    }
}
