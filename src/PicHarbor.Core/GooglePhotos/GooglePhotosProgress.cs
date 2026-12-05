using System.Text.Json.Serialization;

namespace PicHarbor.Core.GooglePhotos;

/// <summary>File preparation progress; TotalFiles is unknown while discovering candidates.</summary>
public sealed record GooglePhotosPreparationProgress(int ProcessedFiles, int? TotalFiles, string CurrentFile, int ScannedFiles = 0);

/// <summary>
/// A raw progress event emitted by gpmc with --json-progress over stderr.
/// </summary>
public sealed class GooglePhotosProgressEvent
{
    /// <summary>Schema version of the progress event.</summary>
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    /// <summary>Event type discriminator (e.g. progress).</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "progress";

    /// <summary>Operation being performed (e.g. upload).</summary>
    [JsonPropertyName("operation")]
    public string Operation { get; set; } = "upload";

    /// <summary>Current phase of operation (hashing, checking, uploading, completed, skipped, error).</summary>
    [JsonPropertyName("phase")]
    public string Phase { get; set; } = string.Empty;

    /// <summary>Absolute path to the file on disk.</summary>
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary>File name.</summary>
    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    /// <summary>Bytes transferred so far.</summary>
    [JsonPropertyName("bytes_completed")]
    public long BytesCompleted { get; set; }

    /// <summary>Total bytes of the file.</summary>
    [JsonPropertyName("bytes_total")]
    public long BytesTotal { get; set; }

    /// <summary>Error message if the operation failed.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>Current retry attempt number (1-based).</summary>
    [JsonPropertyName("retry_attempt")]
    public int? RetryAttempt { get; set; }

    /// <summary>Maximum retry attempts.</summary>
    [JsonPropertyName("retry_max")]
    public int? RetryMax { get; set; }

    /// <summary>Backoff delay in seconds before this retry.</summary>
    [JsonPropertyName("retry_delay")]
    public double? RetryDelay { get; set; }

    /// <summary>Completed units in an operation such as album organization.</summary>
    [JsonPropertyName("phase_processed")]
    public int PhaseProcessed { get; set; }

    /// <summary>Total units in the current operation.</summary>
    [JsonPropertyName("phase_total")]
    public int PhaseTotal { get; set; }

    /// <summary>Frozen per-pair commit route when Phase is "route_frozen" ("joint" or "reconcile").</summary>
    [JsonPropertyName("route")]
    public string? Route { get; set; }

    /// <summary>All associated local file paths for multi-file items (e.g. failed Live Photo photo+video pair).</summary>
    [JsonPropertyName("paths")]
    public List<string>? Paths { get; set; }

    /// <summary>Number of cloud library pages synced during cache initialization/update.</summary>
    [JsonPropertyName("pages")]
    public int Pages { get; set; }

    /// <summary>Number of cloud library items updated during cache sync.</summary>
    [JsonPropertyName("updated")]
    public int Updated { get; set; }
}

/// <summary>
/// Aggregated real-time progress snapshot reporting to the UI.
/// </summary>
public sealed record GooglePhotosProgressSnapshot(
    int TotalFiles,
    int UploadedFiles,
    int SkippedFiles,
    int FailedFiles,
    long TotalBytes,
    long UploadedBytes,
    double OverallPercent,
    double SpeedBytesPerSecond,
    string CurrentFile,
    string CurrentPhase,
    double CurrentFilePercent)
{
    /// <summary>Session stage after file processing: archiving, saving_records, or finishing.</summary>
    public string? Stage { get; init; }
    /// <summary>Completed units within the session stage.</summary>
    public int StageProcessed { get; init; }
    /// <summary>Total units within the session stage.</summary>
    public int StageTotal { get; init; }
}

/// <summary>
/// Summary result of a completed Google Photos synchronization run.
/// </summary>
public sealed record GooglePhotosSyncResult(
    int UploadedCount,
    int SkippedCount,
    int FailedCount,
    long BytesUploaded,
    IReadOnlyDictionary<string, string> UploadedMediaKeys,
    IReadOnlyList<LivePlanWarning>? LiveWarnings = null);

/// <summary>
/// Result of an authentication/connection test.
/// </summary>
public sealed record GooglePhotosAuthTestResult(
    bool Success,
    string? Email,
    string? ErrorMessage,
    string? ExchangedAuthData = null);

/// <summary>
/// Result of a network proxy connectivity test.
/// </summary>
public sealed record GooglePhotosProxyTestResult(
    bool Success,
    long LatencyMs,
    string Message,
    string? NormalizedProxy = null);
