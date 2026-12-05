namespace PicHarbor.Core.Device;

/// <summary>
/// Origin root on the iOS device where a media file was discovered over AFC.
/// </summary>
public enum UsbMediaSource
{
    /// <summary>Camera roll under <c>/DCIM/</c>.</summary>
    Dcim = 0,

    /// <summary>iCloud Photo Library local cache under <c>/PhotoData/CPLAssets/</c>.</summary>
    CplAssets = 1,
}

/// <summary>
/// A single media file discovered on the device, as yielded by the USB enumerator.
/// </summary>
/// <param name="Path">Absolute AFC path on the device, e.g. <c>/DCIM/100APPLE/IMG_0001.HEIC</c>.</param>
/// <param name="Size">Size in bytes as reported by AFC (<c>st_size</c>).</param>
/// <param name="ModifiedAt">Last-modified timestamp from AFC (<c>st_mtime</c>), or <see langword="null"/> if unavailable.</param>
/// <param name="Source">Which AFC media root the file was discovered under.</param>
public sealed record RemoteFile(
    string Path,
    long Size,
    DateTimeOffset? ModifiedAt,
    UsbMediaSource Source = UsbMediaSource.Dcim);

/// <summary>
/// Diagnostic summary of a multi-root USB AFC media scan.
/// </summary>
public sealed record UsbScanDiagnostics(
    int DcimSubfolders,
    int DcimFileCount,
    int CplAssetsFileCount,
    bool SyncDirDetected,
    DateTimeOffset? EarliestModifiedAt,
    DateTimeOffset? LatestModifiedAt)
{
    /// <summary>Total number of media files discovered across all scanned roots.</summary>
    public int TotalFileCount => DcimFileCount + CplAssetsFileCount;

    /// <summary>Formats a concise diagnostic summary for logs and UI status messages.</summary>
    public string FormatSummary()
    {
        var parts = new List<string>
        {
            $"DCIM: {DcimFileCount:N0} 个文件（{DcimSubfolders:N0} 个子目录）",
            $"iCloud 本地同步区 CPLAssets: {CplAssetsFileCount:N0} 个文件",
        };
        if (SyncDirDetected)
        {
            parts.Add("检测到 /PhotoData/Sync 目录");
        }
        if (EarliestModifiedAt is not null && LatestModifiedAt is not null)
        {
            parts.Add($"时间范围 {EarliestModifiedAt.Value.LocalDateTime:yyyy-MM-dd} ~ {LatestModifiedAt.Value.LocalDateTime:yyyy-MM-dd}");
        }
        return string.Join("；", parts);
    }

    /// <summary>Returns a user-facing advisory about iCloud Optimize Storage when applicable.</summary>
    public string? FormatGuidance()
    {
        if (CplAssetsFileCount > 0 || DcimFileCount == 0)
        {
            return "提示：USB 数据线仅能读取设备本地已下载的文件；若照片总数少于相册显示，其余照片可能仅存 iCloud 云端，请在 iPhone/iPad 开启「下载并保留原片」或使用 PicHarbor iOS 端「下载 iCloud 原图」/无线传输。";
        }
        return null;
    }
}

/// <summary>
/// Result of scanning all supported read-only USB AFC media roots.
/// </summary>
public sealed record UsbMediaScanResult(
    IReadOnlyList<RemoteFile> Files,
    UsbScanDiagnostics Diagnostics);

/// <summary>
/// File metadata returned by a read-only <c>afc_get_file_info</c> call.
/// </summary>
/// <param name="Size">Size in bytes (<c>st_size</c>). Zero for directories.</param>
/// <param name="ModifiedAt">Last-modified timestamp (<c>st_mtime</c>), or <see langword="null"/> if it could not be parsed.</param>
/// <param name="IsDirectory">True when AFC reports the entry as a directory (<c>st_ifmt == S_IFDIR</c>).</param>
public sealed record RemoteFileInfo(long Size, DateTimeOffset? ModifiedAt, bool IsDirectory);

/// <summary>
/// Identity of the connected device, captured once at connect time for the run summary and manifest.
/// </summary>
/// <param name="Udid">Unique device identifier reported by usbmuxd.</param>
/// <param name="Name">User-assigned device name (e.g. "Sample iPhone"), or <see langword="null"/> if unavailable.</param>
/// <param name="ProductType">Apple product type (e.g. "iPhone13,3"), or <see langword="null"/> if unavailable.</param>
/// <param name="SerialNumber">Hardware serial number reported by lockdownd (e.g. Apple SerialNumber), or <see langword="null"/> if unavailable.</param>
public sealed record DeviceInfo(string Udid, string? Name, string? ProductType, string? SerialNumber = null);
