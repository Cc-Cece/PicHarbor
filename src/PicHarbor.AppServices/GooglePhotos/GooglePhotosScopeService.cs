using System.Globalization;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;

namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// Pure planning, credential parsing, scope estimation, and archive manual-selection operations for Google Photos sync.
/// </summary>
public sealed class GooglePhotosScopeService
{
    /// <summary>Parses a persisted live-photo strategy token into <see cref="GooglePhotosLiveStrategy"/>.</summary>
    public static GooglePhotosLiveStrategy ParseLiveStrategy(string? value) => value switch
    {
        "motion" => GooglePhotosLiveStrategy.Motion,
        "applePair" => GooglePhotosLiveStrategy.ApplePair,
        "appleReconcile" => GooglePhotosLiveStrategy.AppleReconcile,
        _ => GooglePhotosLiveStrategy.Automatic,
    };

    /// <summary>Formats a <see cref="GooglePhotosLiveStrategy"/> to its persisted config token.</summary>
    public static string FormatLiveStrategy(GooglePhotosLiveStrategy value) => value switch
    {
        GooglePhotosLiveStrategy.Motion => "motion",
        GooglePhotosLiveStrategy.ApplePair => "applePair",
        GooglePhotosLiveStrategy.AppleReconcile => "appleReconcile",
        _ => "automatic",
    };

    /// <summary>Returns <c>true</c> if the active auth method has a non-empty credential.</summary>
    public static bool HasEffectiveCredential(GooglePhotosAuthMethod authMethod, string? oAuthCookie, string? authData)
    {
        string? credential = authMethod == GooglePhotosAuthMethod.OAuthCookie
            ? (!string.IsNullOrWhiteSpace(authData) ? authData : oAuthCookie)
            : authData;
        return !string.IsNullOrWhiteSpace(credential);
    }

    /// <summary>Extracts account email and connection state from <c>auth_data</c> and <c>oauth_token</c>.</summary>
    public static GooglePhotosCredentialState ExtractCredentialState(string? authData, string? oAuthCookie)
    {
        if (string.IsNullOrWhiteSpace(authData))
        {
            if (string.IsNullOrWhiteSpace(oAuthCookie))
            {
                return new GooglePhotosCredentialState(
                    IsConnected: false,
                    Email: null,
                    AccountLabelKey: "GoogleAccountNoCredential",
                    AccountLabelFallback: "未配置凭据");
            }

            return new GooglePhotosCredentialState(
                IsConnected: false,
                Email: null,
                AccountLabelKey: null,
                AccountLabelFallback: string.Empty);
        }

        foreach (string part in authData.Split('&'))
        {
            if (part.StartsWith("Email=", StringComparison.OrdinalIgnoreCase))
            {
                string email = part["Email=".Length..].Replace("%40", "@", StringComparison.Ordinal);
                return new GooglePhotosCredentialState(
                    IsConnected: true,
                    Email: email,
                    AccountLabelKey: null,
                    AccountLabelFallback: string.Empty);
            }
        }

        return new GooglePhotosCredentialState(
            IsConnected: true,
            Email: null,
            AccountLabelKey: "GoogleCredentialNoEmail",
            AccountLabelFallback: "已配置凭据 (未检测到明文邮箱)");
    }

    /// <summary>Resolves the localized connection status banner key and arguments.</summary>
    public static GooglePhotosConnectionStatus ResolveConnectionStatus(
        GooglePhotosAuthMethod authMethod,
        bool isConnected,
        string accountEmail,
        string? oAuthCookie,
        string? authData)
    {
        bool hasCredential = authMethod == GooglePhotosAuthMethod.OAuthCookie
            ? (!string.IsNullOrWhiteSpace(oAuthCookie) || !string.IsNullOrWhiteSpace(authData))
            : !string.IsNullOrWhiteSpace(authData);

        if (isConnected)
        {
            return new GooglePhotosConnectionStatus("FmtGoogleAccountReady", "● 账号已就绪: {0}", accountEmail);
        }

        if (hasCredential)
        {
            return new GooglePhotosConnectionStatus("GoogleCredentialPending", "● 凭据已输入 (待测试验证)");
        }

        return authMethod == GooglePhotosAuthMethod.OAuthCookie
            ? new GooglePhotosConnectionStatus("GoogleCookieMissing", "未配置 Cookie (请填入 oauth_token)")
            : new GooglePhotosConnectionStatus("GoogleAuthDataMissing", "未配置凭据 (请填入 auth_data)");
    }

    /// <summary>Resolves the human-readable target album label for upload item details.</summary>
    public static string ResolveEffectiveAlbumName(GooglePhotosSyncConfig config, IStringLocalizer localizer) => config.AlbumMode switch
    {
        GooglePhotosAlbumMode.CustomName => !string.IsNullOrWhiteSpace(config.CustomAlbumName) ? config.CustomAlbumName : "Google Photos",
        GooglePhotosAlbumMode.AlbumId => !string.IsNullOrWhiteSpace(config.AlbumId) ? config.AlbumId : "Google Photos",
        GooglePhotosAlbumMode.AutoParentDir => localizer.GetString("GoogleSmartAlbum", "Google Photos (智能相册)"),
        _ => "Google Photos",
    };

    /// <summary>Formats a byte count using the Google Photos UI size formatting conventions.</summary>
    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{(double)bytes / (1024 * 1024 * 1024):F2} GB",
        >= 1024L * 1024 => $"{(double)bytes / (1024 * 1024):F1} MB",
        >= 1024L => $"{(double)bytes / 1024:F0} KB",
        _ => $"{bytes} B",
    };

    /// <summary>Returns <c>true</c> if the path extension corresponds to a photo format.</summary>
    public static bool IsPhoto(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".heic" or ".dng" or ".webp" or ".gif" or ".bmp" or ".tiff";
    }

    /// <summary>Parses a manifest entry's capture timestamp (EXIF original preferred, source mtime fallback).</summary>
    public static DateTimeOffset? ParseCaptureDate(ManifestEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.ExifDateTimeOriginalIso) &&
            DateTimeOffset.TryParse(entry.ExifDateTimeOriginalIso, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset exifDt))
        {
            return exifDt;
        }

        if (!string.IsNullOrEmpty(entry.SourceMtimeIso) &&
            DateTimeOffset.TryParse(entry.SourceMtimeIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset mtimeDt))
        {
            return mtimeDt;
        }

        return null;
    }

    /// <summary>Computes candidate counts, total bytes, undated count, and summary resource descriptor for the active scope.</summary>
    public GooglePhotosScopeEstimate EstimateScope(
        string archivePath,
        GooglePhotosScopeMode scopeMode,
        string customTargetPath,
        ScopeFilterSet filters)
    {
        if (scopeMode == GooglePhotosScopeMode.CustomTarget)
        {
            if (string.IsNullOrWhiteSpace(customTargetPath))
            {
                return new GooglePhotosScopeEstimate(0, 0, 0, 0, 0, "GoogleScopePickExternal", "📊 请选择外部目录或文件路径");
            }

            if (Directory.Exists(customTargetPath))
            {
                string[] files = Directory.GetFiles(customTargetPath, "*.*", SearchOption.AllDirectories);
                long size = files.Sum(f => new FileInfo(f).Length);
                return new GooglePhotosScopeEstimate(
                    files.Length, 0, 0, size, 0,
                    "FmtGoogleScopeDir", "📊 外部目录: 共 {0:N0} 个文件，约 {1}",
                    files.Length, FormatSize(size));
            }

            if (File.Exists(customTargetPath))
            {
                long size = new FileInfo(customTargetPath).Length;
                return new GooglePhotosScopeEstimate(
                    1, 0, 0, size, 0,
                    "FmtGoogleScopeFile", "📊 外部单文件: 1 个文件，约 {0}",
                    FormatSize(size));
            }

            return new GooglePhotosScopeEstimate(0, 0, 0, 0, 0, "GoogleScopeMissing", "❌ 指定的路径不存在");
        }

        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new GooglePhotosScopeEstimate(0, 0, 0, 0, 0, "GoogleScopeArchiveInvalid", "📊 归档路径无效");
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
        HashSet<string> manualPaths = journal.GetGooglePhotosManualSelections();

        bool dateFilterActive = filters.HasDateFilter;
        int undated = 0;
        var filtered = new List<ManifestEntry>();

        foreach (ManifestEntry item in manifest)
        {
            if (MediaTypeClassifier.Classify(item.DestPath) == MediaType.Other)
            {
                continue;
            }

            if (scopeMode == GooglePhotosScopeMode.ManualSelection && !manualPaths.Contains(item.DestPath))
            {
                continue;
            }

            if (!filters.IsEntryIncluded(item))
            {
                continue;
            }

            if (dateFilterActive && ScopeFilterSet.ParseCaptureDate(item) is null)
            {
                undated++;
            }

            filtered.Add(item);
        }

        long totalBytes = filtered.Sum(f => f.SizeBytes);
        int photos = filtered.Count(f => IsPhoto(f.DestPath));
        int videos = filtered.Count - photos;

        return new GooglePhotosScopeEstimate(
            filtered.Count,
            photos,
            videos,
            totalBytes,
            undated,
            "FmtGoogleScopeUpload",
            "📊 预计上传 {0:N0} 项 (照片 {1:N0}，视频 {2:N0})，约 {3}",
            filtered.Count,
            photos,
            videos,
            FormatSize(totalBytes));
    }

    /// <summary>Loads manually selected Google Photos items with metadata from the archive journal.</summary>
    public IReadOnlyList<GooglePhotosManualItem> LoadManualSelections(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return [];
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        HashSet<string> manualPaths = journal.GetGooglePhotosManualSelections();
        Dictionary<string, ManifestEntry> manifest = ArchiveRepository.BuildSelectionMap(
            ArchiveRepository.ReadLibraryManifest(archivePath),
            archivePath);

        var result = new List<GooglePhotosManualItem>(manualPaths.Count);
        foreach (string path in manualPaths)
        {
            if (manifest.TryGetValue(path, out ManifestEntry? entry))
            {
                result.Add(new GooglePhotosManualItem(
                    path,
                    ArchivePathResolver.Resolve(entry.ArchiveRoot ?? archivePath, entry.DestPath),
                    ParseCaptureDate(entry)?.ToString("yyyy-MM-dd HH:mm:ss") ?? "N/A",
                    entry.SizeBytes,
                    FormatSize(entry.SizeBytes)));
            }
            else
            {
                string fullPath = Path.Combine(archivePath, path);
                long size = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
                result.Add(new GooglePhotosManualItem(
                    path,
                    fullPath,
                    "N/A",
                    size,
                    FormatSize(size)));
            }
        }

        return result;
    }

    /// <summary>Reads the raw set of manually selected relative paths from the archive journal.</summary>
    public HashSet<string> GetManualSelectionPaths(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        return journal.GetGooglePhotosManualSelections();
    }

    /// <summary>Adds user-picked absolute file paths within <paramref name="archivePath"/> to manual selections.</summary>
    public int AddPickedFiles(string archivePath, IEnumerable<string> filePaths)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return 0;
        }

        var relPaths = new List<string>();
        foreach (string file in filePaths)
        {
            if (file.StartsWith(archivePath, StringComparison.OrdinalIgnoreCase))
            {
                relPaths.Add(Path.GetRelativePath(archivePath, file).Replace('\\', '/'));
            }
        }

        if (relPaths.Count == 0)
        {
            return 0;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.BatchAddGooglePhotosManualSelections(relPaths);
        return relPaths.Count;
    }

    /// <summary>Removes one manually selected item and cascades orphaned autofill entries.</summary>
    public void RemoveManualItem(string archivePath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.BatchRemoveGooglePhotosManualSelections([relativePath]);
        journal.CascadeRemoveOrphanedGooglePhotosAutofills();
    }

    /// <summary>Clears all manually selected items for Google Photos.</summary>
    public void ClearManualSelections(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        journal.ClearGooglePhotosManualSelections();
    }

    /// <summary>Resolves candidate detail item paths and partitions them into existing vs. missing files on disk.</summary>
    public static (List<string> Existing, List<string> Missing) PartitionExistingAndMissingPaths(
        IEnumerable<(string FullPath, string SourcePath)> items,
        string archivePath,
        Func<string, bool>? fileExists = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        var existing = new List<string>();
        var missing = new List<string>();

        foreach (var (fullPath, sourcePath) in items)
        {
            string candidate = !string.IsNullOrWhiteSpace(fullPath) ? fullPath : sourcePath;
            if (!string.IsNullOrWhiteSpace(candidate) && !Path.IsPathRooted(candidate) && !string.IsNullOrWhiteSpace(archivePath))
            {
                candidate = Path.Combine(archivePath, candidate);
            }

            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (exists(candidate))
            {
                existing.Add(candidate);
            }
            else
            {
                missing.Add(candidate);
            }
        }

        return (existing, missing);
    }
}
