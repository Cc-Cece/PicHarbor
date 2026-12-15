using System.Text.Json.Serialization;

namespace PicHarbor.Server.Tasks;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerTaskKind
{
    AndroidBackup,
    GooglePhotosSync,
    IPhoneBackup,
    IPhoneSync,
    AndroidSync,
    LibraryCheck,
    ExifSync,
    DbRepair,
    WirelessTransfer
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerTaskState
{
    Queued,
    Running,
    Paused,
    Interrupted,
    Completed,
    Cancelled,
    Failed
}

public sealed record ServerTaskStatus(
    string TaskId,
    ServerTaskKind Kind,
    ServerTaskState State,
    string LibraryId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int PlannedCount,
    int CompletedCount,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    long TotalBytes,
    long BytesTransferred,
    string? CurrentItem,
    string? ErrorCode,
    string? ErrorMessage,
    double SpeedBytesPerSecond = 0,
    bool SupportsPause = true,
    string? Phase = null);

/// <summary>
/// Stable WebSocket progress event payload consumed by clients on <c>/api/ws/progress</c>.
/// </summary>
public sealed record TaskProgressEvent(
    string Type,
    DateTimeOffset Timestamp,
    string TaskId,
    ServerTaskKind Kind,
    ServerTaskState State,
    int PlannedCount,
    int CompletedCount,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    long TotalBytes,
    long BytesTransferred,
    string? CurrentItem,
    string? ErrorCode,
    string? ErrorMessage,
    double SpeedBytesPerSecond = 0,
    bool SupportsPause = true,
    string? Phase = null);

public sealed record TaskTransferItem(
    string Status,
    string SourcePath,
    string TargetPath,
    string FileName,
    long SizeBytes,
    string SizeText,
    string? Details);

public sealed record StartAndroidBackupRequest(
    string? LibraryId = null,
    string Host = "",
    int Port = 2121,
    string? Username = null,
    string? Password = null,
    string? DeviceId = null,
    string? DeviceModel = null,
    string? DeviceSubdir = null,
    List<string>? SelectedAlbumPaths = null,
    bool? GroupByDevice = null,
    string? OrganizeScheme = null,
    bool IncludePhotos = true,
    bool IncludeVideos = true,
    bool IncludeScreenshots = true,
    bool IncludeHeic = true,
    bool IgnoreSmallImages = true,
    int MinImageKb = 100,
    string? ScopeMode = null,
    bool IncludeUndated = true,
    List<string>? TargetRelativePaths = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null);

public sealed record StartGooglePhotosSyncRequest(
    string? LibraryId = null,
    string? AuthData = null,
    string? Proxy = null,
    int Threads = 2,
    int TimeoutSeconds = 60,
    bool UnlimitedQuality = true,
    bool StorageSaver = false,
    bool SkipExistingFilenames = true,
    List<string>? TargetRelativePaths = null,
    string? ScopeMode = null,
    List<string>? SelectedSubfolders = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null,
    string? CustomTargetPath = null,
    string? AlbumMode = null,
    string? CustomAlbumName = null);

public sealed record StartIPhoneBackupRequest(
    string? LibraryId = null,
    string? DeviceSubdir = null,
    string? OrganizeScheme = null,
    bool? GroupByDevice = null,
    string? ScopeMode = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null,
    List<string>? SelectedSubfolders = null,
    List<string>? TargetRelativePaths = null,
    bool IncludeUndated = true);

public sealed record StartIPhoneSyncRequest(
    string? LibraryId = null,
    string? DeviceModel = null,
    string? DeviceUdid = null,
    string? CustomSyncFolder = null,
    string? AlbumMode = null,
    string? ScopeMode = null,
    List<string>? TargetRelativePaths = null,
    List<string>? SelectedSubfolders = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null);

public sealed record StartAndroidSyncRequest(
    string? LibraryId = null,
    string Host = "",
    int Port = 2121,
    string? Username = null,
    string? Password = null,
    string? RemoteTargetDir = null,
    string? DeviceId = null,
    string? RestoreMode = null,
    string? ScopeMode = null,
    List<string>? TargetRelativePaths = null,
    List<string>? SelectedSubfolders = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null,
    bool ConfirmIdentityMismatch = false);
