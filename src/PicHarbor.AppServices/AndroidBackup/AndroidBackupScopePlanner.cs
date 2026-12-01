using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Android;
using PicHarbor.Core.Organize;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Pure, UI-independent planning and formatting logic for Android backup scope, albums, date presets, and organize schemes.
/// </summary>
public static class AndroidBackupScopePlanner
{
    /// <summary>Gets the built-in default album presets shown before an FTP scan runs.</summary>
    public static IReadOnlyList<AndroidAlbumPreset> DefaultPresets { get; } =
    [
        new("/DCIM/Camera", "AlbumCamera", "📷 相机胶卷 (Camera)", "AlbumCameraDetail", "核心拍摄原片与视频", true),
        new("/Pictures/Screenshots", "AlbumScreenshots", "📱 屏幕截图 (Screenshots)", "AlbumScreenshotsDetail", "系统截图目录", true),
        new("/Pictures/WeiXin", "AlbumWeChat", "💬 微信相册 (WeChat)", "AlbumWeChatDetail", "微信保存的图片与视频", false),
        new("/Download", "AlbumDownloads", "📥 下载内容 (Download)", "AlbumDownloadsDetail", "浏览器和下载内容", false),
    ];

    /// <summary>Builds the canonical device UDID matching <see cref="FtpAndroidBackupClient"/>.</summary>
    public static string BuildDeviceUid(string? androidDeviceId, string? ftpHost) =>
        $"android:{(string.IsNullOrWhiteSpace(androidDeviceId) ? ftpHost : androidDeviceId)}";

    /// <summary>Returns <c>true</c> if the remote path represents Camera, DCIM, or Screenshots.</summary>
    public static bool IsCameraOrScreenshots(string remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath))
        {
            return false;
        }

        string lower = remotePath.ToLowerInvariant();
        return lower.Contains("camera", StringComparison.Ordinal)
            || lower.Contains("dcim", StringComparison.Ordinal)
            || lower.Contains("screenshot", StringComparison.Ordinal);
    }

    /// <summary>Classifies a known Android remote album directory path into a semantic kind token.</summary>
    public static string ClassifyAlbumKind(string remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath))
        {
            return string.Empty;
        }

        string norm = remotePath.TrimEnd('/', '\\').Replace('\\', '/');
        if (norm.EndsWith("/DCIM/Camera", StringComparison.OrdinalIgnoreCase)) return "camera";
        if (norm.EndsWith("/Screenshots", StringComparison.OrdinalIgnoreCase) || norm.EndsWith("/ScreenCapture", StringComparison.OrdinalIgnoreCase)) return "screenshots";
        if (norm.EndsWith("/ScreenRecorder", StringComparison.OrdinalIgnoreCase)) return "screenrecord";
        if (norm.EndsWith("/WeiXin", StringComparison.OrdinalIgnoreCase) || norm.EndsWith("/WeChat", StringComparison.OrdinalIgnoreCase)) return "wechat";
        if (norm.EndsWith("/QQ", StringComparison.OrdinalIgnoreCase)) return "qq";
        if (norm.EndsWith("/Douyin", StringComparison.OrdinalIgnoreCase) || norm.EndsWith("/TikTok", StringComparison.OrdinalIgnoreCase)) return "douyin";
        if (norm.EndsWith("/Download", StringComparison.OrdinalIgnoreCase)) return "download";
        if (norm.EndsWith("/Raw", StringComparison.OrdinalIgnoreCase)) return "raw";
        if (norm.EndsWith("/Lightroom", StringComparison.OrdinalIgnoreCase)) return "lightroom";
        if (norm.EndsWith("/Wallpapers", StringComparison.OrdinalIgnoreCase)) return "wallpapers";
        return string.Empty;
    }

    /// <summary>Returns the localized display label for a known Android album path, or <c>null</c> for unknown paths.</summary>
    public static string? LocalizeAlbumName(string remotePath, IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ClassifyAlbumKind(remotePath) switch
        {
            "camera" => localizer.GetString("AlbumCamera", "📷 相机胶卷 (Camera)"),
            "screenshots" => localizer.GetString("AlbumScreenshots", "📱 屏幕截图 (Screenshots)"),
            "screenrecord" => localizer.GetString("AlbumScreenRecord", "📹 屏幕录制 (Screen Recordings)"),
            "wechat" => localizer.GetString("AlbumWeChat", "💬 微信相册 (WeChat)"),
            "qq" => localizer.GetString("AlbumQq", "🐧 QQ相册 (QQ)"),
            "douyin" => localizer.GetString("AlbumDouyin", "🎵 抖音/TikTok"),
            "download" => localizer.GetString("AlbumDownloads", "📥 下载内容 (Download)"),
            "raw" => localizer.GetString("AlbumRaw", "🎞️ RAW 原片 (Raw)"),
            "lightroom" => localizer.GetString("AlbumLightroom", "🎨 Lightroom 导出"),
            "wallpapers" => localizer.GetString("AlbumWallpapers", "🖼️ 壁纸 (Wallpapers)"),
            _ => null,
        };
    }

    /// <summary>Returns the localized subtitle for a known preset Android album path, or <c>null</c> if none.</summary>
    public static string? LocalizeAlbumDetail(string remotePath, IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return ClassifyAlbumKind(remotePath) switch
        {
            "camera" => localizer.GetString("AlbumCameraDetail", "核心拍摄原片与视频"),
            "screenshots" => localizer.GetString("AlbumScreenshotsDetail", "系统截图目录"),
            "wechat" => localizer.GetString("AlbumWeChatDetail", "微信保存的图片与视频"),
            "download" => localizer.GetString("AlbumDownloadsDetail", "浏览器和下载内容"),
            _ => null,
        };
    }

    /// <summary>
    /// Computes the checked state for every album when switching to <paramref name="mode"/>.
    /// </summary>
    public static IReadOnlyList<bool> ComputeCheckedStatesForScopeMode(
        AndroidBackupScopeSelectionMode mode,
        IReadOnlyList<AndroidAlbumState> albums)
    {
        ArgumentNullException.ThrowIfNull(albums);

        bool[] result = new bool[albums.Count];
        switch (mode)
        {
            case AndroidBackupScopeSelectionMode.Default:
                for (int i = 0; i < albums.Count; i++)
                {
                    result[i] = IsCameraOrScreenshots(albums[i].RemotePath);
                }

                break;

            case AndroidBackupScopeSelectionMode.All:
                Array.Fill(result, true);
                break;

            case AndroidBackupScopeSelectionMode.DateRange:
                bool anyChecked = albums.Any(a => a.IsChecked);
                for (int i = 0; i < albums.Count; i++)
                {
                    result[i] = anyChecked ? albums[i].IsChecked : IsCameraOrScreenshots(albums[i].RemotePath);
                }

                break;

            case AndroidBackupScopeSelectionMode.Advanced:
            default:
                for (int i = 0; i < albums.Count; i++)
                {
                    result[i] = albums[i].IsChecked;
                }

                break;
        }

        return result;
    }

    /// <summary>
    /// Merges discovered FTP albums with previously checked remote paths while preserving user selections.
    /// </summary>
    public static IReadOnlyList<AndroidScannedAlbumPlan> MergeScannedAlbums(
        IReadOnlyList<AndroidAlbumItem> discovered,
        IReadOnlySet<string> previouslyCheckedPaths,
        IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(discovered);
        ArgumentNullException.ThrowIfNull(previouslyCheckedPaths);
        ArgumentNullException.ThrowIfNull(localizer);

        var merged = new List<AndroidScannedAlbumPlan>(discovered.Count);
        foreach (AndroidAlbumItem item in discovered)
        {
            bool isChecked = previouslyCheckedPaths.Contains(item.RemotePath) || item.IsDefaultSelected;
            string displayName = LocalizeAlbumName(item.RemotePath, localizer) ?? item.DisplayName;
            merged.Add(new AndroidScannedAlbumPlan(
                item.RemotePath,
                displayName,
                item.FileCount,
                item.TotalBytes,
                isChecked));
        }

        return merged;
    }

    /// <summary>
    /// Normalizes a user-entered custom album path and validates it is non-empty and not a duplicate.
    /// </summary>
    public static bool TryNormalizeCustomAlbumPath(
        string? rawPath,
        IEnumerable<string> existingPaths,
        out string normalizedPath,
        out string displayName)
    {
        ArgumentNullException.ThrowIfNull(existingPaths);

        string trimmed = (rawPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            normalizedPath = string.Empty;
            displayName = string.Empty;
            return false;
        }

        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        if (existingPaths.Any(p => string.Equals(p, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            normalizedPath = string.Empty;
            displayName = string.Empty;
            return false;
        }

        normalizedPath = trimmed;
        string trimmedTail = trimmed.TrimEnd('/');
        int slashIdx = trimmedTail.LastIndexOf('/');
        string leaf = slashIdx >= 0 ? trimmedTail[(slashIdx + 1)..] : trimmedTail;
        displayName = $"📁 {leaf}";
        return true;
    }

    /// <summary>Builds the localized summary sentence describing the current backup scope.</summary>
    public static string BuildScopeSummary(AndroidBackupScopeSummaryInput input, IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(localizer);

        var checkedAlbums = input.Albums.Where(a => a.IsChecked).ToList();
        string albumPart;
        if (checkedAlbums.Count == 0)
        {
            albumPart = localizer.GetString("AlbumNoneSelected", "未选择任何相册");
        }
        else if (checkedAlbums.Count == input.Albums.Count && input.Albums.Count > 0)
        {
            albumPart = localizer.Format("FmtAlbumAllCount", "全部 {0} 个相册", checkedAlbums.Count);
        }
        else
        {
            var names = checkedAlbums.Take(2).Select(a =>
            {
                string name = a.DisplayName;
                int parenIdx = name.IndexOf('(');
                if (parenIdx > 0)
                {
                    name = name[..parenIdx];
                }

                return name
                    .Replace("📷", string.Empty, StringComparison.Ordinal)
                    .Replace("📱", string.Empty, StringComparison.Ordinal)
                    .Replace("💬", string.Empty, StringComparison.Ordinal)
                    .Replace("📥", string.Empty, StringComparison.Ordinal)
                    .Replace("📁", string.Empty, StringComparison.Ordinal)
                    .Trim();
            }).ToList();

            if (checkedAlbums.Count > 2)
            {
                albumPart = localizer.Format(
                    "FmtAlbumListed",
                    "{0} 等 {1} 个相册",
                    string.Join(localizer.GetString("AlbumNameSeparator", "、"), names),
                    checkedAlbums.Count);
            }
            else
            {
                albumPart = string.Join(localizer.GetString("AlbumNameJoiner", " 与 "), names);
            }
        }

        string typePart = (input.IncludePhotos, input.IncludeVideos) switch
        {
            (true, true) => localizer.GetString("TypePhotoAndVideo", "照片与视频"),
            (true, false) => localizer.GetString("TypePhotoOnly", "仅照片"),
            (false, true) => localizer.GetString("TypeVideoOnly", "仅视频"),
            _ => localizer.GetString("TypeNoMedia", "无媒体类型"),
        };

        string datePart = string.Empty;
        if (input.IsDateRange)
        {
            if (input.DateFrom.HasValue && input.DateTo.HasValue)
            {
                datePart = localizer.Format("FmtDateBetween", "在 {0:yyyy-MM-dd} 至 {1:yyyy-MM-dd} 期间的", input.DateFrom.Value, input.DateTo.Value);
            }
            else if (input.DateFrom.HasValue)
            {
                datePart = localizer.Format("FmtDateFrom", "从 {0:yyyy-MM-dd} 起的", input.DateFrom.Value);
            }
            else if (input.DateTo.HasValue)
            {
                datePart = localizer.Format("FmtDateUntil", "截至 {0:yyyy-MM-dd} 的", input.DateTo.Value);
            }
            else
            {
                datePart = localizer.GetString("DateCustomRange", "按指定日期范围的");
            }
        }

        string filterPart = input.IgnoreSmallImages
            ? localizer.Format("FmtFilterSmall", "，已过滤小于 {0} KB 的小图与临时缓存", input.MinFileSizeKb)
            : string.Empty;

        if (checkedAlbums.Count == 0)
        {
            return localizer.GetString("ScopeNoAlbum", "⚠️ 当前未勾选任何相册，请至少勾选一个相册进行备份。");
        }

        return input.IsDateRange
            ? localizer.Format("FmtScopeBackupRange", "💡 本次范围：将备份 {0} {1} 中的{2}{3}。", datePart, albumPart, typePart, filterPart)
            : localizer.Format("FmtScopeBackupSmart", "💡 本次范围：将智能备份 {0} 中的全部{1}{2}。", albumPart, typePart, filterPart);
    }

    /// <summary>Computes the inclusive local date range for a quick date preset using <paramref name="timeProvider"/>.</summary>
    public static (DateTime From, DateTime To) ComputeDatePreset(AndroidDatePreset preset, TimeProvider? timeProvider = null)
    {
        DateTime today = (timeProvider ?? TimeProvider.System).GetLocalNow().Date;
        DateTime from = preset switch
        {
            AndroidDatePreset.Last30Days => today.AddDays(-30),
            AndroidDatePreset.Last90Days => today.AddDays(-90),
            AndroidDatePreset.Last1Year => today.AddYears(-1),
            AndroidDatePreset.ThisYear => new DateTime(today.Year, 1, 1),
            _ => today.AddDays(-30),
        };
        return (from, today);
    }

    /// <summary>Parses a UI organize-scheme display token into an <see cref="OrganizeScheme"/>.</summary>
    public static OrganizeScheme ParseSchemeToken(string? token) => token switch
    {
        "month (YYYY-MM)" => OrganizeScheme.Month,
        "year-month (YYYY\\YYYY-MM)" => OrganizeScheme.YearMonth,
        "year (YYYY)" => OrganizeScheme.Year,
        "flat" => OrganizeScheme.Flat,
        _ => OrganizeScheme.Month,
    };
}
