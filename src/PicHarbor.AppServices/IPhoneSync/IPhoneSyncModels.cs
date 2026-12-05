using PicHarbor.Core.Organize;

namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// Auto-completion preferences for pairing Live Photo, AAE sidecar, and RAW+JPG companions.
/// </summary>
public sealed record IPhoneAutoCompleteSettings(
    bool LivePhotoPair,
    bool AaeSidecar,
    bool RawJpg)
{
    /// <summary>Gets whether any auto-completion rule is enabled.</summary>
    public bool AnyEnabled => LivePhotoPair || AaeSidecar || RawJpg;
}

/// <summary>
/// Result of applying a probed iPhone identity (UDID + display name) against the archive journal.
/// </summary>
public sealed record IPhoneDeviceIdentityResult(
    bool Changed,
    string? DeviceUdid,
    string DeviceModel,
    bool UdidChanged,
    string? StickyFolderName);

/// <summary>
/// UI-independent record representing a manually selected iPhone restore item.
/// </summary>
public sealed record IPhoneManualItem(
    string RelativePath,
    string FullPath,
    string CapturedAt,
    long SizeBytes,
    string SizeText,
    bool IsAutofilled);

/// <summary>
/// Summary of candidate media matching the current iPhone restore scope filters.
/// </summary>
public sealed record IPhoneScopeEstimate(
    int TotalCount,
    int PhotoCount,
    int VideoCount,
    long TotalBytes,
    int UndatedCandidateCount,
    string SummaryKey,
    string SummaryFallback,
    params object[] SummaryArgs);

/// <summary>
/// Result of adding user-picked/pasted file paths into iPhone manual selections.
/// </summary>
public sealed record IPhonePickedFilesOutcome(
    int AddedCount,
    int IgnoredCount,
    int AutoAddedCount,
    string NotificationKey,
    string NotificationFallback,
    params object[] NotificationArgs);

/// <summary>
/// Aggregated export progress metrics computed from a <see cref="Core.Progress.ProgressSnapshot"/>.
/// </summary>
public sealed record IPhoneExportProgressView(
    double ProgressPercent,
    string ProgressText,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    int RemainingFilesCount,
    double SpeedBytesPerSecond,
    string SpeedText,
    string TransferredSizeText);

/// <summary>
/// Terminal classification for an iPhone sync-folder export run.
/// </summary>
public enum IPhoneExportOutcomeKind
{
    /// <summary>Export completed and sync folder is ready for Apple Devices.</summary>
    Completed,

    /// <summary>Export cancelled by the user.</summary>
    Cancelled,

    /// <summary>Export failed with an exception.</summary>
    Failed,

    /// <summary>Blocked because an application update installation is active.</summary>
    BlockedByUpdateGate,

    /// <summary>Archive directory does not exist.</summary>
    ArchiveMissing,

    /// <summary>Preflight integrity check found broken pairs or missing files.</summary>
    PreflightIntercepted,
}

/// <summary>
/// Final result of an iPhone sync-folder export operation.
/// </summary>
public sealed record IPhoneExportOutcome(
    IPhoneExportOutcomeKind Kind,
    string? ExportedFolder = null,
    int DeletedCount = 0,
    PreflightCheckResult? PreflightResult = null,
    string? ErrorMessage = null);

/// <summary>
/// Result of merging an old iPhone sync folder into a new custom sync folder.
/// </summary>
public sealed record IPhoneSyncFolderMergeOutcome(
    bool Succeeded,
    int CopiedCount = 0,
    int SkippedCount = 0,
    int FailedCount = 0,
    string? ErrorMessage = null);
