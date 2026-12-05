using PicHarbor.AppServices.Search;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using Xunit;

namespace PicHarbor.AppServices.Tests.Search;

public sealed class SearchQueryServiceTests
{
    private static ManifestSearchRow Row(
        string relativePath,
        string? capturedAt = null,
        long sizeBytes = 1000,
        string? cameraMake = null,
        string? cameraModel = null,
        double? lat = null,
        double? lon = null,
        string? mediaId = null)
    {
        DateTimeOffset? captured = capturedAt is null ? null : DateTimeOffset.Parse(capturedAt);
        return new ManifestSearchRow(
            RelativePath: relativePath,
            CapturedAt: captured,
            SizeBytes: sizeBytes,
            CameraMake: cameraMake,
            CameraModel: cameraModel,
            GpsLatitude: lat,
            GpsLongitude: lon)
        {
            MediaId = mediaId,
            Availability = ReplicaState.Available
        };
    }

    private static SearchQueryRequest DefaultRequest(
        string selectedType = "All (全部)",
        SearchViewCategory category = SearchViewCategory.All,
        string? from = null,
        string? to = null,
        string? camera = null,
        bool hasGps = false,
        bool includeHeic = true,
        string? keyword = null,
        IReadOnlySet<string>? pending = null) =>
        new(
            ArchivePath: "/archive",
            FromDate: from,
            ToDate: to,
            SelectedType: selectedType,
            CameraFilter: camera,
            HasGpsOnly: hasGps,
            IncludeHeic: includeHeic,
            FileNameKeyword: keyword,
            Category: category,
            PendingSelectionKeys: pending);

    [Fact]
    public void BuildCriteria_ParsesFiltersAndLivePhotoFlag()
    {
        var req = DefaultRequest(
            selectedType: "live (实况照片)",
            from: "2024-01-01",
            to: "2024-12-31",
            camera: "  iPhone 15 Pro  ",
            hasGps: true,
            includeHeic: false,
            keyword: "IMG_");

        var (criteria, filterLiveOnly) = SearchQueryService.BuildCriteria(req);

        Assert.True(filterLiveOnly);
        Assert.Null(criteria.Type);
        Assert.Equal(new DateTime(2024, 1, 1), criteria.From?.Date);
        Assert.Equal("iPhone 15 Pro", criteria.Camera);
        Assert.True(criteria.HasGps);
        Assert.False(criteria.IncludeHeic);
        Assert.Equal("IMG_", criteria.FileNameKeyword);
    }

    [Fact]
    public void ExecuteQuery_FiltersLivePhotoCompanionsByCategory()
    {
        var rows = new[]
        {
            Row("2024/IMG_0001.HEIC", "2024-05-01T10:00:00Z", cameraModel: "iPhone 15 Pro"),
            Row("2024/IMG_0001.MOV", "2024-05-01T10:00:00Z", cameraModel: "iPhone 15 Pro"),
            Row("2024/CLIP_0002.MP4", "2024-05-02T10:00:00Z", cameraModel: "iPhone 15 Pro"),
            Row("2024/PHOTO_0003.JPG", "2024-05-03T10:00:00Z", cameraModel: "Sony A7")
        };

        SearchQuerySnapshot all = SearchQueryService.ExecuteQuery(rows, DefaultRequest(category: SearchViewCategory.All));
        Assert.Equal(
            new[] { "2024/IMG_0001.HEIC", "2024/CLIP_0002.MP4", "2024/PHOTO_0003.JPG" },
            all.Hits.Select(h => h.RelativePath));
        Assert.Contains("2024/IMG_0001.HEIC", all.LivePairKeys);
        Assert.True(all.LiveVideoFullPathByKey.ContainsKey("2024/IMG_0001.HEIC"));

        SearchQuerySnapshot videosOnly = SearchQueryService.ExecuteQuery(rows, DefaultRequest(category: SearchViewCategory.VideoOnly));
        Assert.Equal(new[] { "2024/CLIP_0002.MP4" }, videosOnly.Hits.Select(h => h.RelativePath));

        SearchQuerySnapshot photosAndLive = SearchQueryService.ExecuteQuery(rows, DefaultRequest(category: SearchViewCategory.PhotoAndLive));
        Assert.Equal(new[] { "2024/IMG_0001.HEIC", "2024/PHOTO_0003.JPG" }, photosAndLive.Hits.Select(h => h.RelativePath));
    }

    [Fact]
    public void ExecuteQuery_ScreenshotCategory_UsesKeywordsAndAspectRatioProbe()
    {
        var rows = new[]
        {
            Row("2024/Screenshot_01.jpg", "2024-05-01T10:00:00Z"),
            Row("2024/tall_no_exif.jpg", "2024-05-02T10:00:00Z"),
            Row("2024/square_no_exif.jpg", "2024-05-03T10:00:00Z"),
            Row("2024/camera_photo.jpg", "2024-05-04T10:00:00Z", cameraModel: "iPhone 15 Pro")
        };

        var probe = new FakeMetadataProbe(new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase)
        {
            ["tall_no_exif.jpg"] = (1179, 2556),
            ["square_no_exif.jpg"] = (1000, 1000)
        });

        SearchQuerySnapshot snap = SearchQueryService.ExecuteQuery(
            rows,
            DefaultRequest(category: SearchViewCategory.Screenshot),
            probe);

        Assert.Equal(
            new[] { "2024/Screenshot_01.jpg", "2024/tall_no_exif.jpg" },
            snap.Hits.Select(h => h.RelativePath));
    }

    [Fact]
    public void ExecuteQuery_PendingTransferCategory_FiltersBySelectionKeyOrRelativePath()
    {
        var rows = new[]
        {
            Row("2024/a.jpg", "2024-05-01T10:00:00Z", mediaId: "m-1"),
            Row("2024/b.jpg", "2024-05-02T10:00:00Z"),
            Row("2024/c.jpg", "2024-05-03T10:00:00Z")
        };

        var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "#media/m-1", "2024/b.jpg" };
        SearchQuerySnapshot snap = SearchQueryService.ExecuteQuery(
            rows,
            DefaultRequest(category: SearchViewCategory.PendingTransfer, pending: pending));

        Assert.Equal(new[] { "2024/a.jpg", "2024/b.jpg" }, snap.Hits.Select(h => h.RelativePath));

        SearchQuerySnapshot emptySnap = SearchQueryService.ExecuteQuery(
            rows,
            DefaultRequest(category: SearchViewCategory.PendingTransfer, pending: null));
        Assert.Empty(emptySnap.Hits);
    }

    [Fact]
    public void SortHits_OrdersByCapturedWithUndatedLast_AndSupportsSizeAndCamera()
    {
        var hits = new List<MediaSearchHit>
        {
            new("b.jpg", null, 500, MediaType.Photo),
            new("a.jpg", DateTimeOffset.Parse("2024-01-01T00:00:00Z"), 2000, MediaType.Photo),
            new("c.jpg", DateTimeOffset.Parse("2024-06-01T00:00:00Z"), 100, MediaType.Photo)
        };
        var display = new Dictionary<string, SearchDisplayMeta>(StringComparer.OrdinalIgnoreCase)
        {
            ["a.jpg"] = new("Sony", ""),
            ["b.jpg"] = new("Canon", ""),
            ["c.jpg"] = new("Apple", "")
        };

        SearchQueryService.SortHits(hits, display, SearchSortMode.Captured, descending: true);
        Assert.Equal(new[] { "c.jpg", "a.jpg", "b.jpg" }, hits.Select(h => h.RelativePath));

        SearchQueryService.SortHits(hits, display, SearchSortMode.Size, descending: false);
        Assert.Equal(new[] { "c.jpg", "b.jpg", "a.jpg" }, hits.Select(h => h.RelativePath));

        SearchQueryService.SortHits(hits, display, SearchSortMode.Camera, descending: false);
        Assert.Equal(new[] { "c.jpg", "b.jpg", "a.jpg" }, hits.Select(h => h.RelativePath));

        SearchQueryService.SortHits(hits, display, SearchSortMode.FileName, descending: true);
        Assert.Equal(new[] { "c.jpg", "b.jpg", "a.jpg" }, hits.Select(h => h.RelativePath));
    }

    [Fact]
    public void ComputeDatePresetRange_ReturnsExpectedBounds()
    {
        var today = new DateOnly(2026, 6, 15);

        Assert.Equal((null, null), SearchQueryService.ComputeDatePresetRange(SearchDatePreset.All, today));
        Assert.Equal((new DateOnly(2026, 1, 1), today), SearchQueryService.ComputeDatePresetRange(SearchDatePreset.ThisYear, today));
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)), SearchQueryService.ComputeDatePresetRange(SearchDatePreset.LastYear, today));
        Assert.Equal((today.AddDays(-90), today), SearchQueryService.ComputeDatePresetRange(SearchDatePreset.Last90Days, today));
        Assert.Equal((today.AddDays(-30), today), SearchQueryService.ComputeDatePresetRange(SearchDatePreset.Last30Days, today));
        Assert.Null(SearchQueryService.ComputeDatePresetRange(SearchDatePreset.Custom, today));
    }

    [Fact]
    public void ExecuteQuery_ExcludesAuxiliarySidecars_ToMatchMediaTotal()
    {
        var now = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var rows = new List<ManifestSearchRow>
        {
            new("2026/05/IMG_0001.HEIC", now, 1_000_000, "Apple", "iPhone 16 Pro", null, null),
            new("2026/05/IMG_0001.AAE", now, 2_048, null, null, null, null),
            new("2026/05/IMG_0002.MOV", now, 5_000_000, "Apple", "iPhone 16 Pro", null, null),
            new("2026/05/IMG_0003.PNG", now, 500_000, null, null, null, null),
            new("2026/05/IMG_0003.AAE", now, 1_024, null, null, null, null),
        };

        var request = new SearchQueryRequest(
            ArchivePath: @"C:\Archive",
            FromDate: null,
            ToDate: null,
            SelectedType: "All (全部)",
            CameraFilter: null,
            HasGpsOnly: false,
            IncludeHeic: true,
            FileNameKeyword: null,
            Category: SearchViewCategory.All);

        SearchQuerySnapshot snapshot = SearchQueryService.ExecuteQuery(rows, request);
        Assert.Equal(3, snapshot.Hits.Count);
        Assert.DoesNotContain(snapshot.Hits, h => h.Type == MediaType.Other);
    }

    private sealed class FakeMetadataProbe(Dictionary<string, (int Width, int Height)> dimsByFileName) : IMediaMetadataProbe
    {
        public (int Width, int Height)? GetDimensions(string fullPath)
        {
            string name = Path.GetFileName(fullPath);
            return dimsByFileName.TryGetValue(name, out var dims) ? dims : null;
        }

        public string? FindLivePhotoStill(string videoPath) => null;
        public string? FindLivePhotoVideo(string photoPath) => null;
    }
}
