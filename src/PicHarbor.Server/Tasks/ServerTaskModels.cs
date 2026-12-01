using System.Text.Json.Serialization;

namespace PicHarbor.Server.Tasks;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerTaskKind
{
    AndroidBackup,
    GooglePhotosSync,
    IPhoneBackup
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerTaskState
{
    Queued,
    Running,
    Paused,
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
    string? ErrorMessage);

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
    string? ErrorMessage);

public sealed record StartAndroidBackupRequest(
    string LibraryId,
    string Host,
    int Port = 2121,
    string? Username = null,
    string? Password = null,
    string? DeviceId = null,
    string? DeviceModel = null,
    string? DeviceSubdir = null,
    List<string>? SelectedAlbumPaths = null,
    bool GroupByDevice = true,
    string? OrganizeScheme = null,
    bool IncludePhotos = true,
    bool IncludeVideos = true,
    bool IncludeScreenshots = true,
    bool IncludeHeic = true);

public sealed record StartGooglePhotosSyncRequest(
    string LibraryId,
    string? AuthData = null,
    string? Proxy = null,
    int Threads = 2,
    int TimeoutSeconds = 60,
    bool UnlimitedQuality = true,
    bool StorageSaver = false,
    bool SkipExistingFilenames = true,
    List<string>? TargetRelativePaths = null);

public sealed record StartIPhoneBackupRequest(
    string LibraryId,
    string? DeviceSubdir = null,
    string? OrganizeScheme = null);
