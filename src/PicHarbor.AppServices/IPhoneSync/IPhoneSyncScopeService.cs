using System.Text;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;

namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// UI-independent device-identity resolution, sticky sync-folder lookup, scope estimation,
/// manual-selection CRUD, auto-pair matching, and preflight checks for iPhone Sync.
/// </summary>
public sealed class IPhoneSyncScopeService
{
    private readonly TimeProvider timeProvider;

    /// <summary>Creates a new <see cref="IPhoneSyncScopeService"/>.</summary>
    public IPhoneSyncScopeService(TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Returns the device folder name used for the default sync directory (sticky when established).</summary>
    public static string ResolveSyncFolderDeviceName(string? stickyFolderName, string? deviceModel) =>
        string.IsNullOrWhiteSpace(stickyFolderName)
            ? (string.IsNullOrWhiteSpace(deviceModel) ? "iPhone" : deviceModel)
            : stickyFolderName;

    /// <summary>Computes the effective sync directory path from custom folder override or archive default.</summary>
    public static string BuildEffectiveSyncFolder(
        string archivePath,
        string customSyncFolder,
        string? stickyFolderName,
        string? deviceModel) =>
        string.IsNullOrWhiteSpace(customSyncFolder)
            ? (string.IsNullOrWhiteSpace(archivePath) ? string.Empty : Path.Combine(archivePath, ".AppleSync", ResolveSyncFolderDeviceName(stickyFolderName, deviceModel)))
            : customSyncFolder;

    /// <summary>Formats byte sizes using the iPhone Sync UI formatting conventions.</summary>
    public static string FormatByteSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < units.Length - 1)
        {
            order++;
            len /= 1024;
        }

        return $"{len:0.##} {units[order]}";
    }

    /// <summary>Returns <c>true</c> if the file extension corresponds to a photo format.</summary>
    public static bool IsPhotoExtension(string ext) =>
        ext.ToLowerInvariant() is ".jpg" or ".jpeg" or ".heic" or ".png" or ".webp" or ".dng" or ".cr2" or ".nef" or ".arw";

    /// <summary>
    /// Applies probed device identity (UDID + display name), migrates legacy name-keyed journal rows on rename,
    /// and resolves the sticky sync-folder name.
    /// </summary>
    public IPhoneDeviceIdentityResult ApplyDeviceIdentity(
        string archivePath,
        string? currentUdid,
        string currentModel,
        bool stickyResolvedForCurrentIdentity,
        string? incomingUdid,
        string? incomingDisplayName,
        string? productType)
    {
        string? newUdid = string.IsNullOrWhiteSpace(incomingUdid) ? currentUdid : incomingUdid;
        string newName = string.IsNullOrWhiteSpace(incomingDisplayName) ? currentModel : incomingDisplayName;
        bool udidChanged = !string.Equals(newUdid, currentUdid, StringComparison.Ordinal);
        bool nameChanged = !string.Equals(newName, currentModel, StringComparison.Ordinal);

        if (!udidChanged && !nameChanged && stickyResolvedForCurrentIdentity)
        {
            return new IPhoneDeviceIdentityResult(false, newUdid, newName, false, null);
        }

        var deviceRef = new IPhoneDeviceRef(newUdid, newName);
        if (nameChanged && !string.IsNullOrWhiteSpace(currentModel) &&
            !string.IsNullOrWhiteSpace(archivePath) && Directory.Exists(archivePath))
        {
            try
            {
                using var journal = TransferJournal.Open(archivePath);
                journal.RenameIPhoneDeviceLegacyRows(deviceRef, currentModel);
            }
            catch
            {
                // Best-effort legacy row migration.
            }
        }

        string? sticky = ResolveStickyFolderName(archivePath, deviceRef, newName, productType);
        return new IPhoneDeviceIdentityResult(true, newUdid, newName, udidChanged, sticky);
    }

    /// <summary>Resolves the sticky sync-folder name from the archive journal or registers a collision-free name.</summary>
    public string? ResolveStickyFolderName(string archivePath, IPhoneDeviceRef deviceRef, string deviceModel, string? productType)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return null;
        }

        try
        {
            using var journal = TransferJournal.OpenReadOnly(archivePath);
            IPhoneDeviceRecord? row = journal.GetIPhoneDevice(deviceRef);
            if (!string.IsNullOrWhiteSpace(row?.FolderName))
            {
                return row.FolderName;
            }

            if (deviceRef.HasUdid)
            {
                using var writable = TransferJournal.Open(archivePath);
                return writable.RegisterOrUpdateDevice(
                    deviceRef.Udid!,
                    deviceModel,
                    productType,
                    deviceRef.Udid,
                    "iPhone",
                    timeProvider.GetUtcNow());
            }
        }
        catch
        {
            // Fall back to display name when archive journal is unavailable.
        }

        return null;
    }

    /// <summary>Returns <c>true</c> if the archive journal has a prior sync record for <paramref name="deviceRef"/>.</summary>
    public bool HasPreviousSync(string archivePath, IPhoneDeviceRef deviceRef)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return false;
        }

        try
        {
            using var journal = TransferJournal.OpenReadOnly(archivePath);
            return journal.GetIPhoneDevice(deviceRef) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Reads the previously recorded sync folder for <paramref name="deviceRef"/>, if any.</summary>
    public string? GetRecordedSyncFolder(string archivePath, IPhoneDeviceRef deviceRef)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return null;
        }

        try
        {
            using var journal = TransferJournal.OpenReadOnly(archivePath);
            return journal.GetIPhoneDevice(deviceRef)?.SyncFolder;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Records a deferred sync-folder merge to execute on the next export.</summary>
    public void RecordPendingSyncFolderMerge(string archivePath, string deviceKey, string oldFolder, string newFolder)
    {
        using var journal = TransferJournal.Open(archivePath);
        journal.SetPendingSyncFolderMerge(deviceKey, oldFolder, newFolder);
    }

    /// <summary>Reads the set of manually selected relative paths for <paramref name="deviceRef"/>.</summary>
    public HashSet<string> GetManualSelectionPaths(string archivePath, IPhoneDeviceRef deviceRef)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        return journal.GetManualSelections(deviceRef);
    }

    /// <summary>Loads manually selected items with manifest/file metadata for <paramref name="deviceRef"/>.</summary>
    public IReadOnlyList<IPhoneManualItem> LoadManualSelections(string archivePath, IPhoneDeviceRef deviceRef)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return [];
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        Dictionary<string, bool> autofilledMap = journal.GetManualSelectionsWithAutofilled(deviceRef);
        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
        Dictionary<string, ManifestEntry> dict = ArchiveRepository.BuildSelectionMap(manifest, archivePath);

        var result = new List<IPhoneManualItem>(autofilledMap.Count);
        foreach (var (path, isAutofilled) in autofilledMap)
        {
            string normPath = path.Replace('\\', '/');
            if (dict.TryGetValue(normPath, out ManifestEntry? entry))
            {
                result.Add(new IPhoneManualItem(
                    normPath,
                    ArchivePathResolver.Resolve(entry.ArchiveRoot ?? archivePath, entry.DestPath),
                    entry.ExifDateTimeOriginalIso ?? entry.SourceMtimeIso ?? "N/A",
                    entry.SizeBytes,
                    FormatByteSize(entry.SizeBytes),
                    isAutofilled));
            }
            else
            {
                string fullP = Path.Combine(archivePath, normPath);
                long size = 0;
                string sizeStr = "0 B";
                string timeStr = "N/A";
                if (File.Exists(fullP))
                {
                    var fi = new FileInfo(fullP);
                    size = fi.Length;
                    sizeStr = FormatByteSize(size);
                    timeStr = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                }

                result.Add(new IPhoneManualItem(normPath, fullP, timeStr, size, sizeStr, isAutofilled));
            }
        }

        return result;
    }

    /// <summary>Computes candidate counts, total bytes, undated count, and summary resource descriptor.</summary>
    public IPhoneScopeEstimate EstimateScope(
        string archivePath,
        string deviceModel,
        IPhoneRestoreScopeMode scopeMode,
        IReadOnlySet<string>? manualPaths,
        ScopeFilterSet filters)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new IPhoneScopeEstimate(0, 0, 0, 0, 0, "MsgTargetDirNotExist", "目标归档路径不存在");
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);

        var config = new IPhoneExportConfig
        {
            DeviceModel = deviceModel,
            ScopeMode = scopeMode,
            ManualSelectedPaths = manualPaths is null ? null : new HashSet<string>(manualPaths, StringComparer.OrdinalIgnoreCase),
            Filters = filters,
        };

        bool dateFilterActive = filters.HasDateFilter;
        int undated = 0;
        var filtered = new List<ManifestEntry>();
        foreach (ManifestEntry entry in manifest)
        {
            if (!config.IsEntryIncluded(entry))
            {
                continue;
            }

            if (dateFilterActive && ScopeFilterSet.ParseCaptureDate(entry) is null)
            {
                undated++;
            }

            filtered.Add(entry);
        }

        int photoCount = filtered.Count(e => IsPhotoExtension(Path.GetExtension(e.DestPath)));
        int videoCount = filtered.Count - photoCount;
        long totalBytes = filtered.Sum(e => e.SizeBytes);

        return new IPhoneScopeEstimate(
            filtered.Count,
            photoCount,
            videoCount,
            totalBytes,
            undated,
            "ScopeSummaryText",
            "📊 当前筛选结果: 预计恢复 {0} 项 (照片 {1}，视频 {2})，约 {3}",
            filtered.Count,
            photoCount,
            videoCount,
            FormatByteSize(totalBytes));
    }

    /// <summary>
    /// Validates picked/pasted file paths against the archive, adds archived files to manual selections,
    /// and applies configured Live Photo / AAE / RAW+JPG auto-completion.
    /// </summary>
    public IPhonePickedFilesOutcome ProcessPickedFiles(
        string archivePath,
        IPhoneDeviceRef deviceRef,
        IEnumerable<string> rawPaths,
        IPhoneAutoCompleteSettings autoComplete,
        IStringLocalizer localizer)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new IPhonePickedFilesOutcome(0, 0, 0, "MsgTargetDirNotExist", "目标归档路径不存在");
        }

        int addedCount = 0;
        int ignoredCount = 0;
        string? processError = null;

        try
        {
            using var journal = TransferJournal.Open(archivePath);
            foreach (string rawPath in rawPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                if (!IsSubPathOf(archivePath, rawPath))
                {
                    ignoredCount++;
                    continue;
                }

                string relPath = Path.GetRelativePath(archivePath, rawPath).Replace('\\', '/');
                if (!journal.IsFileArchivedAndDone(relPath))
                {
                    ignoredCount++;
                    continue;
                }

                if (journal.AddManualSelection(deviceRef, relPath))
                {
                    addedCount++;
                }
            }
        }
        catch (Exception ex)
        {
            processError = ex.Message;
        }

        int autoAddedCount = 0;
        if (autoComplete.AnyEnabled)
        {
            try
            {
                using var journal = TransferJournal.Open(archivePath);
                IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
                var currentPaths = journal.GetManualSelections(deviceRef).ToList();
                IReadOnlyList<MediaPairSuggestion> suggestions = MediaPairMatcher.FindMissingPairs(
                    currentPaths,
                    manifest,
                    autoComplete.LivePhotoPair,
                    autoComplete.AaeSidecar,
                    autoComplete.RawJpg);

                if (suggestions.Count > 0)
                {
                    var autoAdd = suggestions.Select(s => s.SelectionKey).ToList();
                    journal.BatchAddManualSelections(deviceRef, autoAdd, isAutofilled: true);
                    autoAddedCount = autoAdd.Count;
                }
            }
            catch
            {
                // Auto-completion is best-effort.
            }
        }

        if (addedCount > 0 || ignoredCount > 0 || autoAddedCount > 0)
        {
            if (autoAddedCount > 0)
            {
                string sampleText = autoAddedCount == 1
                    ? localizer.GetString("FmtPairOne", "1 项配对")
                    : localizer.Format("FmtPairMany", "{0} 项配对", autoAddedCount);
                return new IPhonePickedFilesOutcome(
                    addedCount, ignoredCount, autoAddedCount,
                    "MsgPickedWithAutoPairNotice",
                    "✨ 成功挑选 {0} 项照片！已根据配置自动补全了 {1} 项 Live Photo/侧车配对文件（如 {2}）。在「查看/编辑清单」中已标注 [🪄 来自自动补全] 标记。",
                    addedCount, autoAddedCount, sampleText);
            }

            if (ignoredCount == 0)
            {
                return new IPhonePickedFilesOutcome(
                    addedCount, 0, 0,
                    "MsgPickedSuccess",
                    "✅ 成功添加 {0} 项照片到挑选清单。",
                    addedCount);
            }

            return new IPhonePickedFilesOutcome(
                addedCount, ignoredCount, 0,
                "MsgPickedWithIgnored",
                "⚠️ 成功添加 {0} 项照片。（已自动忽略 {1} 项不在归档库中的文件）",
                addedCount, ignoredCount);
        }

        if (processError is not null)
        {
            return new IPhonePickedFilesOutcome(0, 0, 0, "FmtProcessError", "❌ 过程出现错误: {0}", processError);
        }

        return new IPhonePickedFilesOutcome(0, 0, 0, "MsgPickedAlreadyExists", "ℹ️ 选中的文件已存在于挑选清单中。");
    }

    /// <summary>Finds missing Live Photo / AAE / RAW+JPG companion files for the current manual selection.</summary>
    public IReadOnlyList<MediaPairSuggestion> FindMissingPairs(
        string archivePath,
        IReadOnlyList<string> currentPaths,
        IPhoneAutoCompleteSettings autoComplete)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath) || currentPaths.Count == 0)
        {
            return [];
        }

        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
        return MediaPairMatcher.FindMissingPairs(
            currentPaths,
            manifest,
            autoComplete.LivePhotoPair,
            autoComplete.AaeSidecar,
            autoComplete.RawJpg);
    }

    /// <summary>Persists auto-fixed companion selection keys into manual selections.</summary>
    public void AddAutoFixedPairs(string archivePath, IPhoneDeviceRef deviceRef, IEnumerable<string> selectionKeys)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.BatchAddManualSelections(deviceRef, selectionKeys, isAutofilled: true);
    }

    /// <summary>Removes one manual selection item for <paramref name="deviceRef"/>.</summary>
    public void RemoveManualSelection(string archivePath, IPhoneDeviceRef deviceRef, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.RemoveManualSelection(deviceRef, relativePath);
    }

    /// <summary>Clears all manual selections for <paramref name="deviceRef"/>.</summary>
    public void ClearManualSelections(string archivePath, IPhoneDeviceRef deviceRef)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.ClearManualSelections(deviceRef);
    }

    /// <summary>Runs the pre-export integrity check for broken Live Photo pairs and missing disk files.</summary>
    public PreflightCheckResult RunPreflightCheck(string archivePath, IPhoneExportConfig config)
    {
        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
        var targetFiles = manifest.Where(config.IsEntryIncluded).Select(e => e.DestPath).ToList();
        return ExportPreflightCheck.ValidateBeforeExport(archivePath, targetFiles, manifest);
    }

    /// <summary>Formats the localized preflight interception modal body.</summary>
    public static string FormatPreflightMessage(PreflightCheckResult preflightResult, IStringLocalizer localizer)
    {
        var sb = new StringBuilder();
        if (preflightResult.BrokenLivePhotoPairs.Count > 0)
        {
            sb.AppendLine(localizer.Format(
                "MsgPreflightBrokenPairs",
                "💡 检测到 {0} 项媒体缺失配对的 Live Photo 动态视频/侧车组件：",
                preflightResult.BrokenLivePhotoPairs.Count));
            foreach (string item in preflightResult.BrokenLivePhotoPairs.Take(5))
            {
                sb.AppendLine($"  • {item}");
            }

            if (preflightResult.BrokenLivePhotoPairs.Count > 5)
            {
                sb.AppendLine(localizer.Format("FmtMoreItems", "  ... 等共 {0} 项", preflightResult.BrokenLivePhotoPairs.Count));
            }
        }

        if (preflightResult.MissingPhysicalFiles.Count > 0)
        {
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            sb.AppendLine(localizer.Format(
                "MsgPreflightMissingFiles",
                "❌ 检测到 {0} 项文件在 PC 磁盘上已被移动或删除：",
                preflightResult.MissingPhysicalFiles.Count));
            foreach (string item in preflightResult.MissingPhysicalFiles.Take(5))
            {
                sb.AppendLine($"  • {item}");
            }
        }

        return sb.ToString();
    }

    private static bool IsSubPathOf(string rootPath, string candidatePath)
    {
        string fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string fullCandidate = Path.GetFullPath(candidatePath);
        return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }
}
