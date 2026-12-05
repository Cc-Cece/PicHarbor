using PicHarbor.Core.Search;

namespace PicHarbor.AppServices.Search;

/// <summary>Sort key for media search results.</summary>
public enum SearchSortMode
{
    /// <summary>Order by capture timestamp (undated items last).</summary>
    Captured = 0,
    /// <summary>Order by file name.</summary>
    FileName = 1,
    /// <summary>Order by file size in bytes.</summary>
    Size = 2,
    /// <summary>Order by media type.</summary>
    MediaType = 3,
    /// <summary>Order by camera model.</summary>
    Camera = 4
}

/// <summary>Top-level gallery category filter.</summary>
public enum SearchViewCategory
{
    /// <summary>All media (excluding Live Photo companion videos).</summary>
    All = 0,
    /// <summary>Standalone videos (excluding Live Photo companion videos).</summary>
    VideoOnly = 1,
    /// <summary>Photos and Live Photos (excluding standalone videos).</summary>
    PhotoAndLive = 2,
    /// <summary>Screenshots detected by type, name, or aspect ratio.</summary>
    Screenshot = 3,
    /// <summary>Items currently in the manual pending-transfer list.</summary>
    PendingTransfer = 4,
    /// <summary>Static photos (excluding standalone videos and Live Photos).</summary>
    PhotoOnly = 5,
    /// <summary>Live Photos only (images paired with a companion Live Photo video).</summary>
    LivePhoto = 6,
    /// <summary>Media imported from the Watch Folder (Inbox virtual device).</summary>
    WatchFolder = 7
}

/// <summary>Quick date-range presets for media search.</summary>
public enum SearchDatePreset
{
    /// <summary>No date restriction.</summary>
    All = 0,
    /// <summary>January 1 of the current year through today.</summary>
    ThisYear = 1,
    /// <summary>Full previous calendar year.</summary>
    LastYear = 2,
    /// <summary>Trailing 90 days through today.</summary>
    Last90Days = 3,
    /// <summary>Trailing 30 days through today.</summary>
    Last30Days = 4,
    /// <summary>User-specified custom date range.</summary>
    Custom = 5
}

/// <summary>Destination target for manual transfer selection updates.</summary>
public enum ManualSelectionTarget
{
    /// <summary>Apply to iPhone, Android, and Google Photos together.</summary>
    Unified = 0,
    /// <summary>Apply to iPhone sync manual selection.</summary>
    IPhone = 1,
    /// <summary>Apply to Android sync manual selection.</summary>
    Android = 2,
    /// <summary>Apply to Google Photos manual selection.</summary>
    GooglePhotos = 3
}

/// <summary>Outcome classification of a search execution.</summary>
public enum SearchExecutionStatus
{
    /// <summary>Search completed successfully.</summary>
    Succeeded,
    /// <summary>Archive directory does not exist and has no cached catalog.</summary>
    TargetDirectoryMissing,
    /// <summary>Archive SQLite database was not found.</summary>
    DatabaseNotFound,
    /// <summary>Search was cancelled before completion.</summary>
    Cancelled,
    /// <summary>Search failed with an unexpected error.</summary>
    Failed
}

/// <summary>Formatted camera model and GPS display metadata for a search row.</summary>
/// <param name="Camera">Trimmed camera model string.</param>
/// <param name="Gps">Formatted GPS coordinate string, or empty.</param>
public sealed record SearchDisplayMeta(string Camera, string Gps);

/// <summary>User-supplied filter parameters for a media search execution.</summary>
public sealed record SearchQueryRequest(
    string ArchivePath,
    string? FromDate,
    string? ToDate,
    string SelectedType,
    string? CameraFilter,
    bool HasGpsOnly,
    bool IncludeHeic,
    string? FileNameKeyword,
    SearchViewCategory Category,
    IReadOnlySet<string>? PendingSelectionKeys = null);

/// <summary>Current manual selection sets across sync targets.</summary>
public sealed record ManualSelectionContext(
    IReadOnlySet<string> IPhoneKeys,
    IReadOnlySet<string> AndroidKeys,
    IReadOnlySet<string> GooglePhotosKeys)
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Empty manual selection context.</summary>
    public static ManualSelectionContext Empty { get; } = new(EmptySet, EmptySet, EmptySet);
}

/// <summary>Result snapshot produced by a pure search query evaluation.</summary>
public sealed record SearchQuerySnapshot(
    List<MediaSearchHit> Hits,
    Dictionary<string, SearchDisplayMeta> DisplayByPath,
    List<string> CameraModels,
    HashSet<string> LivePairKeys,
    Dictionary<string, string> LiveVideoFullPathByKey);

/// <summary>Summary outcome returned by <see cref="SearchSessionService.ExecuteSearchAsync"/>.</summary>
public sealed record SearchExecutionOutcome(
    SearchExecutionStatus Status,
    int TotalHits,
    IReadOnlyList<string> CameraModels,
    string? ErrorMessage = null);

/// <summary>UI-independent projection of a single search result row.</summary>
public sealed record SearchResultItemModel(
    string RelativePath,
    string? MediaId,
    bool IsOffline,
    string FullPath,
    string CapturedAt,
    string SizeText,
    string MediaType,
    string MediaTypeIcon,
    string CameraModel,
    string GpsCoordinates,
    bool HasThumbnail,
    bool IsVideo,
    bool IsLivePhoto,
    int PixelWidth,
    int PixelHeight,
    bool IsManualSelectedForIPhone,
    bool IsManualSelectedForAndroid,
    bool IsManualSelectedForGooglePhotos,
    bool IsSyncedToGooglePhotos);

/// <summary>A single loaded page of search result items and updated pagination state.</summary>
public sealed record SearchPageResult(
    IReadOnlyList<SearchResultItemModel> Items,
    int TotalHits,
    int LoadedCount,
    bool HasMoreItems);
