using PicHarbor.Core.GooglePhotos;

namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// Persisted configuration snapshot for the Google Photos sync workflow.
/// </summary>
public sealed class GooglePhotosConfigSnapshot
{
    /// <summary>Authentication method (OAuth Cookie or Android auth_data).</summary>
    public GooglePhotosAuthMethod AuthMethod { get; set; } = GooglePhotosAuthMethod.OAuthCookie;

    /// <summary>Browser OAuth cookie credential.</summary>
    public string OAuthCookie { get; set; } = string.Empty;

    /// <summary>Detected or stored Google account email.</summary>
    public string AccountEmail { get; set; } = string.Empty;

    /// <summary>Android auth_data token string.</summary>
    public string AuthData { get; set; } = string.Empty;

    /// <summary>Optional HTTP/SOCKS proxy string.</summary>
    public string Proxy { get; set; } = string.Empty;

    /// <summary>Target album assignment mode.</summary>
    public GooglePhotosAlbumMode AlbumMode { get; set; } = GooglePhotosAlbumMode.None;

    /// <summary>Custom album name when <see cref="AlbumMode"/> is <see cref="GooglePhotosAlbumMode.CustomName"/>.</summary>
    public string CustomAlbumName { get; set; } = string.Empty;

    /// <summary>Existing album media key when <see cref="AlbumMode"/> is <see cref="GooglePhotosAlbumMode.AlbumId"/>.</summary>
    public string AlbumId { get; set; } = string.Empty;

    /// <summary>Concurrent upload worker count.</summary>
    public int Threads { get; set; } = 3;

    /// <summary>Use Pixel unlimited original quality.</summary>
    public bool UnlimitedQuality { get; set; } = true;

    /// <summary>Use Storage Saver quality.</summary>
    public bool StorageSaver { get; set; }

    /// <summary>Live Photo upload strategy.</summary>
    public GooglePhotosLiveStrategy LiveStrategy { get; set; } = GooglePhotosLiveStrategy.ApplePair;

    /// <summary>Skip files whose filename already exists in the cloud.</summary>
    public bool SkipExistingFilenames { get; set; }

    /// <summary>Optional custom gpmc repository path.</summary>
    public string GpmcPath { get; set; } = string.Empty;

    /// <summary>Per-request network timeout in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Automatic retry attempts per failed upload.</summary>
    public int AutoRetryAttempts { get; set; } = 3;

    /// <summary>Delay between retries in seconds.</summary>
    public double RetryDelaySeconds { get; set; } = 2.0;
}

/// <summary>
/// Extracted account identity state derived from <c>auth_data</c> and <c>oauth_token</c>.
/// </summary>
public sealed record GooglePhotosCredentialState(
    bool IsConnected,
    string? Email,
    string? AccountLabelKey,
    string AccountLabelFallback);

/// <summary>
/// Localized connection status descriptor.
/// </summary>
public sealed record GooglePhotosConnectionStatus(
    string ResourceKey,
    string Fallback,
    params object[] Args);

/// <summary>
/// Result of testing network proxy reachability to Google Photos.
/// </summary>
public sealed record GooglePhotosProxyTestOutcome(
    bool Success,
    string Message,
    string? NormalizedProxyToAdopt);

/// <summary>
/// Result of testing Google Photos credentials.
/// </summary>
public sealed record GooglePhotosAuthTestOutcome(
    bool Success,
    string? Email,
    string? ExchangedAuthData,
    string? ErrorMessage);

/// <summary>
/// Summary of candidate media matching the current Google Photos scope filters.
/// </summary>
public sealed record GooglePhotosScopeEstimate(
    int TotalFiles,
    int PhotoCount,
    int VideoCount,
    long TotalBytes,
    int UndatedCandidateCount,
    string SummaryKey,
    string SummaryFallback,
    params object[] SummaryArgs);

/// <summary>
/// Pure model representing a manually selected archive item queued for Google Photos upload.
/// </summary>
public sealed record GooglePhotosManualItem(
    string RelativePath,
    string FullPath,
    string CapturedAt,
    long SizeBytes,
    string SizeText);

/// <summary>
/// Classification of an individual processed upload item.
/// </summary>
public enum GooglePhotosSyncItemKind
{
    /// <summary>Uploaded successfully.</summary>
    Uploaded,

    /// <summary>Skipped because already present in Google Photos.</summary>
    Skipped,

    /// <summary>Failed during upload.</summary>
    Failed,
}

/// <summary>
/// UI-independent record of a single uploaded, skipped, or failed Google Photos item.
/// </summary>
public sealed record GooglePhotosSyncItemRecord(
    GooglePhotosSyncItemKind Kind,
    string SourcePath,
    string TargetPath,
    string FullPath,
    long SizeBytes,
    string FileSizeText,
    string StatusText,
    string Details);

/// <summary>
/// Aggregated progress metrics computed from a raw <see cref="GooglePhotosProgressSnapshot"/>.
/// </summary>
public sealed record GooglePhotosProgressView(
    double ProgressPercent,
    bool IsIndeterminate,
    bool IsFinalizing,
    bool SuppressFinalizationUpdate,
    int UploadedCount,
    int SkippedCount,
    int FailedCount,
    int RemainingCount,
    long UploadedBytes,
    long TotalBytes,
    string TransferredSizeText,
    double SpeedBytesPerSecond,
    string SpeedText,
    TimeSpan? Eta,
    string CurrentFile,
    string PhaseToken,
    string CurrentPhase,
    double CurrentFilePercent,
    string ProgressKey,
    string ProgressFallback,
    object[] ProgressArgs);

/// <summary>
/// Terminal classification for a Google Photos start, resume, or retry run.
/// </summary>
public enum GooglePhotosSessionOutcomeKind
{
    /// <summary>Run completed normally.</summary>
    Completed,

    /// <summary>Run paused at user request with progress retained.</summary>
    Paused,

    /// <summary>Run stopped/cancelled by the user.</summary>
    Stopped,

    /// <summary>Run failed with an exception.</summary>
    Failed,

    /// <summary>Upload preparation threw an exception.</summary>
    PrepareFailed,

    /// <summary>No eligible candidate files matched the selected scope.</summary>
    NoCandidates,

    /// <summary>Resume requested when every planned file was already uploaded or skipped.</summary>
    AllAlreadyDone,

    /// <summary>Retry requested when no failed items are tracked.</summary>
    NoFailedToRetry,

    /// <summary>Retry requested but all previously failed files are missing on disk.</summary>
    RetryTargetsMissing,

    /// <summary>Blocked because an application update installation is active.</summary>
    BlockedByUpdateGate,
}

/// <summary>
/// Result returned by <see cref="GooglePhotosSessionService"/> run operations.
/// </summary>
public sealed record GooglePhotosSessionOutcome(
    GooglePhotosSessionOutcomeKind Kind,
    int UploadedCount = 0,
    int SkippedCount = 0,
    int FailedCount = 0,
    int ActivePlanTotalFiles = 0,
    string? ErrorMessage = null);
