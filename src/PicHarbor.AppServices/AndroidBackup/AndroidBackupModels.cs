using PicHarbor.Core.Android;
using PicHarbor.Core.Transfer;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Android backup selection scope mode.
/// </summary>
public enum AndroidBackupScopeSelectionMode
{
    /// <summary>Default smart selection (Camera + Screenshots).</summary>
    Default,

    /// <summary>All discovered albums.</summary>
    All,

    /// <summary>Filtered by capture/modified date range.</summary>
    DateRange,

    /// <summary>Manual/custom album selection.</summary>
    Advanced,
}

/// <summary>
/// Quick date-range preset for Android backup scope filtering.
/// </summary>
public enum AndroidDatePreset
{
    /// <summary>Today minus 30 days through today.</summary>
    Last30Days,

    /// <summary>Today minus 90 days through today.</summary>
    Last90Days,

    /// <summary>Today minus 1 year through today.</summary>
    Last1Year,

    /// <summary>January 1 of the current year through today.</summary>
    ThisYear,
}

/// <summary>
/// Connection parameters for an Android LAN FTP server.
/// </summary>
public sealed record AndroidFtpEndpoint(string Host, int Port, string User, string Password);

/// <summary>
/// Built-in default album preset descriptor.
/// </summary>
public sealed record AndroidAlbumPreset(
    string RemotePath,
    string NameKey,
    string NameFallback,
    string DetailKey,
    string DetailFallback,
    bool DefaultChecked);

/// <summary>
/// Immutable snapshot of an album option used by scope planning and summary formatting.
/// </summary>
public sealed record AndroidAlbumState(
    string RemotePath,
    string DisplayName,
    bool IsChecked,
    bool IsCustom = false,
    int ListedFileCount = -1,
    long ListedBytes = 0);

/// <summary>
/// Result of merging newly discovered FTP albums with previous selection state.
/// </summary>
public sealed record AndroidScannedAlbumPlan(
    string RemotePath,
    string DisplayName,
    int ListedFileCount,
    long ListedBytes,
    bool IsChecked);

/// <summary>
/// Input for formatting the human-readable backup scope summary sentence.
/// </summary>
public sealed record AndroidBackupScopeSummaryInput(
    IReadOnlyList<AndroidAlbumState> Albums,
    bool IsDateRange,
    DateTime? DateFrom,
    DateTime? DateTo,
    bool IncludePhotos,
    bool IncludeVideos,
    bool IgnoreSmallImages,
    int MinFileSizeKb);

/// <summary>
/// Persisted configuration snapshot for the Android Backup workflow.
/// </summary>
public sealed class AndroidBackupConfigSnapshot
{
    /// <summary>Target archive root path.</summary>
    public string DestinationPath { get; set; } = string.Empty;

    /// <summary>Selected organize scheme display token.</summary>
    public string SelectedScheme { get; set; } = string.Empty;

    /// <summary>Android FTP host/IP address.</summary>
    public string FtpHost { get; set; } = "192.168.1.100";

    /// <summary>Android FTP port.</summary>
    public int FtpPort { get; set; } = 2121;

    /// <summary>Android FTP username.</summary>
    public string FtpUser { get; set; } = "anonymous";

    /// <summary>Android FTP password (plaintext in memory; protected at rest by the config store).</summary>
    public string FtpPassword { get; set; } = string.Empty;

    /// <summary>Detected or user-assigned Android device display name.</summary>
    public string DeviceName { get; set; } = "Pixel 8";

    /// <summary>Bound internal device serial/identifier.</summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>Whether the device identifier has been confirmed.</summary>
    public bool DeviceIdConfirmed { get; set; }

    /// <summary>Minimum photo size in KiB when filtering small images.</summary>
    public int MinFileSizeKb { get; set; } = 100;

    /// <summary>Whether to ignore small non-video images.</summary>
    public bool IgnoreSmallImages { get; set; } = true;

    /// <summary>Whether to include photo files.</summary>
    public bool IncludePhotos { get; set; } = true;

    /// <summary>Whether to include video files.</summary>
    public bool IncludeVideos { get; set; } = true;
}

/// <summary>
/// Backup verification and deleted-photo policy flags read from application settings.
/// </summary>
public sealed record BackupVerificationSettings(
    bool StrictBackupVerification,
    bool FastBackupVerification,
    bool RebackupDeletedPhotos);

/// <summary>
/// Parameters required to launch the device pairing workflow.
/// </summary>
public sealed record AndroidPairingRequest(
    string DeviceName,
    string TargetDeviceId,
    AndroidFtpEndpoint Endpoint);

/// <summary>
/// Result of resolving and locking the archive subfolder for an Android device.
/// </summary>
public sealed record AndroidArchiveFolderResolution(
    bool Confirmed,
    string FolderName,
    bool WasNewlyPrompted,
    string? InfoLogMessage);

/// <summary>
/// Localized status payload for the device-identity banner.
/// </summary>
public sealed record AndroidIdentityStatus(
    string ResourceKey,
    string Fallback,
    bool IsWarning,
    params object[] Args);

/// <summary>
/// Outcome of probing the Android device's identity file over FTP.
/// </summary>
public sealed record AndroidIdentityReadResult(
    bool Executed,
    bool AdoptedNewId,
    string? AdoptedDeviceId,
    string? ResolvedDisplayName,
    AndroidIdentityStatus? Status);

/// <summary>
/// Request to generate (or reuse) and bind a device identifier to the connected Android phone.
/// </summary>
public sealed record AndroidBindIdentityRequest(
    AndroidFtpEndpoint Endpoint,
    string DeviceName,
    string CurrentDeviceId,
    string DestinationPath,
    IReadOnlyList<string> BoundWirelessCodes);

/// <summary>
/// Outcome of generating/pairing and persisting a device identifier.
/// </summary>
public sealed record AndroidBindIdentityResult(
    bool Succeeded,
    bool CancelledByUser,
    string? AssignedSerial,
    string? ResolvedDisplayName,
    bool MigratedHistory,
    string? InfoLogMessage,
    AndroidIdentityStatus? Status);

/// <summary>
/// Result of testing connectivity to an Android FTP server.
/// </summary>
public sealed record AndroidConnectionTestResult(bool Succeeded, string? ErrorMessage = null);

/// <summary>
/// Result of scanning media albums on an Android FTP server.
/// </summary>
public sealed record AndroidAlbumScanResult(
    bool Succeeded,
    IReadOnlyList<AndroidAlbumItem> DiscoveredAlbums,
    string? ErrorMessage = null);

/// <summary>
/// UI-independent record of a single file processed during Android incremental backup.
/// </summary>
public sealed record AndroidTransferItemRecord(
    CopyStatus Status,
    string SourcePath,
    string TargetPath,
    string FullPath,
    long SizeBytes,
    string FileSizeText,
    string StatusText,
    string Details);

/// <summary>
/// Input request for executing an Android incremental backup run.
/// </summary>
public sealed record AndroidBackupRequest(
    AndroidFtpEndpoint Endpoint,
    string DeviceId,
    string DeviceModel,
    string DestinationPath,
    string DeviceSubdir,
    string SelectedSchemeToken,
    IReadOnlyList<string> SelectedAlbumPaths,
    AndroidBackupFilterOptions FilterOptions,
    DateTime? DateFrom,
    DateTime? DateTo);

/// <summary>
/// Terminal classification for an Android incremental backup execution.
/// </summary>
public enum AndroidBackupOutcomeKind
{
    /// <summary>Backup completed normally (with zero or more failed files).</summary>
    Completed,

    /// <summary>No eligible media files matched the selected albums and filters.</summary>
    Empty,

    /// <summary>Backup was cancelled by the user.</summary>
    Cancelled,

    /// <summary>Backup terminated due to an unhandled exception.</summary>
    Failed,

    /// <summary>Blocked because an application update installation is active.</summary>
    BlockedByUpdateGate,

    /// <summary>Blocked because archive protection (App Lock / Vault) could not be confirmed.</summary>
    BlockedByProtection,

    /// <summary>No albums were selected for backup.</summary>
    NoAlbumsSelected,
}

/// <summary>
/// Final summary returned by <see cref="AndroidBackupOrchestrator.RunBackupAsync"/>.
/// </summary>
public sealed record AndroidBackupOutcome(
    AndroidBackupOutcomeKind Kind,
    int PlannedItems = 0,
    int TotalFiles = 0,
    int CopiedCount = 0,
    int SkippedCount = 0,
    int FailedCount = 0,
    long BytesCopied = 0,
    TimeSpan Elapsed = default,
    string? ErrorMessage = null);
