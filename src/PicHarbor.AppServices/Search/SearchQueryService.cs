using System.Globalization;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;

namespace PicHarbor.AppServices.Search;

/// <summary>
/// Pure query building, filtering, sorting, display metadata, and page-item projection for media search.
/// </summary>
public static class SearchQueryService
{
    /// <summary>Builds <see cref="MediaSearchCriteria"/> and live-photo filter flag from a request.</summary>
    public static (MediaSearchCriteria Criteria, bool FilterLiveOnly) BuildCriteria(SearchQueryRequest request)
    {
        DateTimeOffset? fromDate = DateTimeOffset.TryParse(request.FromDate, CultureInfo.InvariantCulture, out DateTimeOffset f) ? f : null;
        DateTimeOffset? toDate = DateTimeOffset.TryParse(request.ToDate, CultureInfo.InvariantCulture, out DateTimeOffset t) ? t : null;
        bool filterLiveOnly = request.SelectedType.Contains("live", StringComparison.Ordinal)
            || request.SelectedType.Contains("实况", StringComparison.Ordinal);
        MediaType? mediaType = filterLiveOnly ? null : ParseMediaType(request.SelectedType);

        var criteria = new MediaSearchCriteria(
            From: fromDate,
            To: toDate,
            Type: mediaType,
            Camera: string.IsNullOrWhiteSpace(request.CameraFilter) ? null : request.CameraFilter.Trim(),
            HasGps: request.HasGpsOnly,
            IncludeHeic: request.IncludeHeic,
            FileNameKeyword: string.IsNullOrWhiteSpace(request.FileNameKeyword) ? null : request.FileNameKeyword);

        return (criteria, filterLiveOnly);
    }

    /// <summary>Executes search criteria, Live Photo pairing, and category filtering against manifest rows.</summary>
    public static SearchQuerySnapshot ExecuteQuery(
        IReadOnlyList<ManifestSearchRow> rows,
        SearchQueryRequest request,
        IMediaMetadataProbe? metadataProbe = null)
    {
        var (criteria, filterLiveOnly) = BuildCriteria(request);
        List<MediaSearchHit> found = MediaSearch.Find(rows, criteria).ToList();
        // Exclude sidecar / auxiliary files (e.g. .AAE) from gallery counts and entries so gallery
        // totals match storage card Media Items (媒体总数), unless explicitly querying MediaType.Other.
        if (criteria.Type != MediaType.Other)
        {
            found = found.Where(h => h.Type != MediaType.Other).ToList();
        }

        var livePairs = LivePhotoDetector.FindLibraryPairs(rows);
        var liveKeys = livePairs
            .SelectMany(p => new[] { p.Image, p.Video })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rowBySelectionKey = new Dictionary<string, ManifestSearchRow>(rows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ManifestSearchRow row in rows)
        {
            string key = row.MediaId is null ? row.RelativePath.Replace('\\', '/') : "#media/" + row.MediaId;
            rowBySelectionKey.TryAdd(key, row);
        }

        var videoByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in livePairs)
        {
            if (rowBySelectionKey.TryGetValue(pair.Video, out ManifestSearchRow? row)
                && row.Availability == ReplicaState.Available)
            {
                videoByKey.TryAdd(
                    pair.Image,
                    ArchivePathResolver.Resolve(row.ArchiveRoot ?? request.ArchivePath, row.RelativePath));
            }
        }

        if (filterLiveOnly)
        {
            found = found.Where(h => liveKeys.Contains(h.SelectionKey)).ToList();
        }

        Dictionary<string, SearchDisplayMeta> display = BuildDisplayMetadata(rows);

        found = request.Category switch
        {
            SearchViewCategory.All => found
                .Where(h => h.Type != MediaType.Video || !liveKeys.Contains(h.SelectionKey))
                .ToList(),
            SearchViewCategory.VideoOnly => found
                .Where(h => h.Type == MediaType.Video && !liveKeys.Contains(h.SelectionKey))
                .ToList(),
            SearchViewCategory.PhotoAndLive => found
                .Where(h => h.Type != MediaType.Video)
                .ToList(),
            SearchViewCategory.PhotoOnly => found
                .Where(h => h.Type != MediaType.Video && !liveKeys.Contains(h.SelectionKey))
                .ToList(),
            SearchViewCategory.LivePhoto => found
                .Where(h => h.Type != MediaType.Video && liveKeys.Contains(h.SelectionKey))
                .ToList(),
            SearchViewCategory.WatchFolder => found
                .Where(h => (h.Type != MediaType.Video || !liveKeys.Contains(h.SelectionKey))
                    && (h.RelativePath.StartsWith("Inbox/", StringComparison.OrdinalIgnoreCase)
                        || h.RelativePath.StartsWith("Inbox\\", StringComparison.OrdinalIgnoreCase)))
                .ToList(),
            SearchViewCategory.Screenshot => found
                .Where(h => IsScreenshotHit(
                    h,
                    display.TryGetValue(h.RelativePath, out SearchDisplayMeta? d) ? d.Camera : null,
                    request.ArchivePath,
                    metadataProbe))
                .ToList(),
            SearchViewCategory.PendingTransfer => request.PendingSelectionKeys is { Count: > 0 } pending
                ? found.Where(h => pending.Contains(h.SelectionKey) || pending.Contains(h.RelativePath)).ToList()
                : new List<MediaSearchHit>(),
            _ => found
        };

        return new SearchQuerySnapshot(
            found,
            display,
            ExtractDistinctCameraModels(rows),
            liveKeys,
            videoByKey);
    }

    /// <summary>Sorts search hits in place according to the selected sort mode and direction.</summary>
    public static void SortHits(
        List<MediaSearchHit> hits,
        IReadOnlyDictionary<string, SearchDisplayMeta> displayByPath,
        SearchSortMode sortMode,
        bool descending)
    {
        int sign = descending ? -1 : 1;
        hits.Sort((left, right) =>
        {
            int compared = sortMode switch
            {
                SearchSortMode.FileName => string.Compare(
                    Path.GetFileName(left.RelativePath),
                    Path.GetFileName(right.RelativePath),
                    StringComparison.OrdinalIgnoreCase),
                SearchSortMode.Size => left.SizeBytes.CompareTo(right.SizeBytes),
                SearchSortMode.MediaType => left.Type.CompareTo(right.Type),
                SearchSortMode.Camera => string.Compare(
                    CameraOf(left, displayByPath),
                    CameraOf(right, displayByPath),
                    StringComparison.OrdinalIgnoreCase),
                _ => CompareCaptured(left.CapturedAt, right.CapturedAt, descending)
            };

            if (sortMode != SearchSortMode.Captured)
            {
                compared *= sign;
            }

            return compared != 0
                ? compared
                : string.CompareOrdinal(left.RelativePath, right.RelativePath);
        });
    }

    /// <summary>Computes the inclusive date range for a preset, or <see langword="null"/> for custom.</summary>
    public static (DateOnly? From, DateOnly? To)? ComputeDatePresetRange(SearchDatePreset preset, DateOnly today) =>
        preset switch
        {
            SearchDatePreset.All => (null, null),
            SearchDatePreset.ThisYear => (new DateOnly(today.Year, 1, 1), today),
            SearchDatePreset.LastYear => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            SearchDatePreset.Last90Days => (today.AddDays(-90), today),
            SearchDatePreset.Last30Days => (today.AddDays(-30), today),
            SearchDatePreset.Custom => null,
            _ => (null, null)
        };

    /// <summary>Builds a lookup of formatted camera model and GPS display metadata keyed by relative path.</summary>
    public static Dictionary<string, SearchDisplayMeta> BuildDisplayMetadata(IReadOnlyList<ManifestSearchRow> rows)
    {
        var display = new Dictionary<string, SearchDisplayMeta>(rows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ManifestSearchRow row in rows)
        {
            display[row.RelativePath] = new SearchDisplayMeta(row.CameraModel?.Trim() ?? "", FormatGps(row));
        }

        return display;
    }

    /// <summary>Returns distinct, sorted non-empty camera models from manifest rows.</summary>
    public static List<string> ExtractDistinctCameraModels(IReadOnlyList<ManifestSearchRow> rows)
    {
        return rows
            .Select(row => row.CameraModel?.Trim())
            .Where(model => !string.IsNullOrEmpty(model))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(model => model, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Projects a slice of hits into UI-independent page items with dimensions and selection flags.</summary>
    public static List<SearchResultItemModel> BuildPageItems(
        IReadOnlyList<MediaSearchHit> hits,
        int startIndex,
        int count,
        string archivePath,
        IReadOnlyDictionary<string, SearchDisplayMeta> displayByPath,
        ManualSelectionContext manualSelection,
        IReadOnlySet<string> googleSyncedPaths,
        IMediaMetadataProbe? metadataProbe = null)
    {
        var list = new List<SearchResultItemModel>(count);
        for (int i = 0; i < count; i++)
        {
            MediaSearchHit hit = hits[startIndex + i];
            string fullPath = ArchivePathResolver.Resolve(hit.ArchiveRoot ?? archivePath, hit.RelativePath);
            bool isVideo = hit.Type == MediaType.Video;

            string cameraName = "";
            string gps = "";
            if (displayByPath.TryGetValue(hit.RelativePath, out SearchDisplayMeta? meta))
            {
                cameraName = meta.Camera;
                gps = meta.Gps;
            }

            int pixelWidth = 0;
            int pixelHeight = 0;
            bool isLive = false;

            if (metadataProbe is not null && File.Exists(fullPath))
            {
                (int Width, int Height)? dims = metadataProbe.GetDimensions(fullPath);
                if (dims.HasValue)
                {
                    pixelWidth = dims.Value.Width;
                    pixelHeight = dims.Value.Height;
                }

                if (isVideo)
                {
                    string? still = metadataProbe.FindLivePhotoStill(fullPath);
                    if (still is not null)
                    {
                        isLive = true;
                        if (pixelWidth <= 0 || pixelHeight <= 0)
                        {
                            (int Width, int Height)? stillDims = metadataProbe.GetDimensions(still);
                            if (stillDims.HasValue)
                            {
                                pixelWidth = stillDims.Value.Width;
                                pixelHeight = stillDims.Value.Height;
                            }
                        }
                    }
                }
                else
                {
                    string? pairedVideo = metadataProbe.FindLivePhotoVideo(fullPath);
                    if (pairedVideo is not null)
                    {
                        isLive = true;
                    }
                }
            }

            if (pixelWidth <= 0 || pixelHeight <= 0)
            {
                if (hit.Type == MediaType.Screenshot)
                {
                    pixelWidth = 1179;
                    pixelHeight = 2556;
                }
                else if (isVideo)
                {
                    pixelWidth = 1920;
                    pixelHeight = 1080;
                }
                else
                {
                    pixelWidth = 4032;
                    pixelHeight = 3024;
                }
            }

            list.Add(new SearchResultItemModel(
                RelativePath: hit.RelativePath,
                MediaId: hit.MediaId,
                IsOffline: hit.Availability != ReplicaState.Available,
                FullPath: fullPath,
                CapturedAt: hit.CapturedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "N/A",
                SizeText: ByteSize.Humanize(hit.SizeBytes),
                MediaType: hit.Type.ToString().ToLowerInvariant(),
                MediaTypeIcon: GetMediaTypeIcon(hit.Type),
                CameraModel: cameraName,
                GpsCoordinates: gps,
                HasThumbnail: isVideo || hit.Type is MediaType.Photo or MediaType.Screenshot,
                IsVideo: isVideo,
                IsLivePhoto: isLive,
                PixelWidth: pixelWidth,
                PixelHeight: pixelHeight,
                IsManualSelectedForIPhone: manualSelection.IPhoneKeys.Contains(hit.SelectionKey) || manualSelection.IPhoneKeys.Contains(hit.RelativePath),
                IsManualSelectedForAndroid: manualSelection.AndroidKeys.Contains(hit.SelectionKey) || manualSelection.AndroidKeys.Contains(hit.RelativePath),
                IsManualSelectedForGooglePhotos: manualSelection.GooglePhotosKeys.Contains(hit.SelectionKey) || manualSelection.GooglePhotosKeys.Contains(hit.RelativePath),
                IsSyncedToGooglePhotos: googleSyncedPaths.Contains(hit.SelectionKey) || googleSyncedPaths.Contains(hit.RelativePath)));
        }

        return list;
    }

    /// <summary>Determines whether a hit should be classified as a screenshot.</summary>
    public static bool IsScreenshotHit(
        MediaSearchHit hit,
        string? cameraModel,
        string? archiveRoot,
        IMediaMetadataProbe? metadataProbe = null)
    {
        if (hit.Type == MediaType.Screenshot)
        {
            return true;
        }

        string relLower = hit.RelativePath.ToLowerInvariant();
        string nameLower = Path.GetFileName(hit.RelativePath).ToLowerInvariant();
        if (relLower.Contains("screenshot", StringComparison.Ordinal)
            || relLower.Contains("screen_shot", StringComparison.Ordinal)
            || relLower.Contains("screen-shot", StringComparison.Ordinal)
            || relLower.Contains("截屏", StringComparison.Ordinal)
            || relLower.Contains("屏幕截图", StringComparison.Ordinal)
            || nameLower.StartsWith("screenshot", StringComparison.Ordinal)
            || nameLower.StartsWith("screen", StringComparison.Ordinal))
        {
            return true;
        }

        if (metadataProbe is not null && string.IsNullOrWhiteSpace(cameraModel) && !string.IsNullOrWhiteSpace(archiveRoot))
        {
            string ext = Path.GetExtension(hit.RelativePath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp")
            {
                string fullPath = ArchivePathResolver.Resolve(hit.ArchiveRoot ?? archiveRoot, hit.RelativePath);
                (int Width, int Height)? dims = metadataProbe.GetDimensions(fullPath);
                if (dims.HasValue && dims.Value.Width > 0 && dims.Value.Height > 0)
                {
                    double ratio = Math.Max(dims.Value.Width, dims.Value.Height)
                        / (double)Math.Min(dims.Value.Width, dims.Value.Height);
                    if (ratio >= 1.75)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Parses a UI media-type selector label into a <see cref="MediaType"/> filter.</summary>
    public static MediaType? ParseMediaType(string selected)
    {
        if (selected.StartsWith("photo", StringComparison.Ordinal)) return MediaType.Photo;
        if (selected.StartsWith("video", StringComparison.Ordinal)) return MediaType.Video;
        if (selected.StartsWith("screenshot", StringComparison.Ordinal)) return MediaType.Screenshot;
        if (selected.StartsWith("other", StringComparison.Ordinal)) return MediaType.Other;
        return null;
    }

    /// <summary>Returns the display icon glyph for a <see cref="MediaType"/>.</summary>
    public static string GetMediaTypeIcon(MediaType type) => type switch
    {
        MediaType.Photo => "📷",
        MediaType.Video => "🎬",
        MediaType.Screenshot => "📱",
        _ => "📁"
    };

    private static string CameraOf(MediaSearchHit hit, IReadOnlyDictionary<string, SearchDisplayMeta> displayByPath) =>
        displayByPath.TryGetValue(hit.RelativePath, out SearchDisplayMeta? meta) ? meta.Camera : "";

    private static int CompareCaptured(DateTimeOffset? left, DateTimeOffset? right, bool descending)
    {
        if (left is null && right is null) return 0;
        if (left is null) return 1;
        if (right is null) return -1;

        int compared = left.Value.CompareTo(right.Value);
        return descending ? -compared : compared;
    }

    private static string FormatGps(ManifestSearchRow row)
    {
        if (row.GpsLatitude is not double latitude || row.GpsLongitude is not double longitude)
        {
            return "";
        }

        return string.Create(CultureInfo.InvariantCulture, $"{latitude:0.#####}, {longitude:0.#####}");
    }
}
