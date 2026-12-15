using PicHarbor.AppServices.Search;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Storage;
using Xunit;

namespace PicHarbor.AppServices.Tests.Search;

public sealed class SearchSessionServiceTests
{
    private static ManifestSearchRow Row(string path, string capturedAt, long size, string? camera = null) =>
        new(
            RelativePath: path,
            CapturedAt: DateTimeOffset.Parse(capturedAt),
            SizeBytes: size,
            CameraMake: null,
            CameraModel: camera,
            GpsLatitude: null,
            GpsLongitude: null)
        {
            Availability = ReplicaState.Available
        };

    private static SearchQueryRequest Request(string archivePath = "/archive") =>
        new(
            ArchivePath: archivePath,
            FromDate: null,
            ToDate: null,
            SelectedType: "All (全部)",
            CameraFilter: null,
            HasGpsOnly: false,
            IncludeHeic: true,
            FileNameKeyword: null,
            Category: SearchViewCategory.All);

    [Fact]
    public async Task ExecuteSearchAndPaginate_RespectsBatchBoundariesAndSelectionFlags()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var catalog = new FakeSearchCatalogReader
        {
            Rows =
            [
                Row("2024/1.jpg", "2024-01-01T10:00:00Z", 100, "iPhone 15"),
                Row("2024/2.jpg", "2024-01-02T10:00:00Z", 200, "iPhone 15"),
                Row("2024/3.jpg", "2024-01-03T10:00:00Z", 300, "Sony A7"),
                Row("2024/4.jpg", "2024-01-04T10:00:00Z", 400, "Sony A7"),
                Row("2024/5.jpg", "2024-01-05T10:00:00Z", 500, "Canon R6")
            ],
            GoogleSyncedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2024/2.jpg" }
        };

        using var service = new SearchSessionService(catalog, batchSize: 2);

        SearchExecutionOutcome outcome = await service.ExecuteSearchAsync(Request(), SearchSortMode.Captured, sortDescending: false, ct);

        Assert.Equal(SearchExecutionStatus.Succeeded, outcome.Status);
        Assert.Equal(5, outcome.TotalHits);
        Assert.Equal(new[] { "Canon R6", "iPhone 15", "Sony A7" }, outcome.CameraModels);
        Assert.True(service.HasMoreItems);

        var selection = new ManualSelectionContext(
            IPhoneKeys: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2024/1.jpg" },
            AndroidKeys: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2024/3.jpg" },
            GooglePhotosKeys: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        SearchPageResult? page1 = await service.LoadNextPageAsync("/archive", selection, ct);
        Assert.NotNull(page1);
        Assert.Equal(2, page1!.Items.Count);
        Assert.Equal(2, page1.LoadedCount);
        Assert.True(page1.HasMoreItems);
        Assert.True(page1.Items[0].IsManualSelectedForIPhone);
        Assert.True(page1.Items[1].IsSyncedToGooglePhotos);

        SearchPageResult? page2 = await service.LoadNextPageAsync("/archive", selection, ct);
        Assert.NotNull(page2);
        Assert.Equal(2, page2!.Items.Count);
        Assert.Equal(4, page2.LoadedCount);
        Assert.True(page2.HasMoreItems);
        Assert.True(page2.Items[0].IsManualSelectedForAndroid);

        SearchPageResult? page3 = await service.LoadNextPageAsync("/archive", selection, ct);
        Assert.NotNull(page3);
        Assert.Single(page3!.Items);
        Assert.Equal(5, page3.LoadedCount);
        Assert.False(page3.HasMoreItems);
        Assert.False(service.HasMoreItems);

        SearchPageResult? page4 = await service.LoadNextPageAsync("/archive", selection, ct);
        Assert.Null(page4);
    }

    [Fact]
    public async Task ExecuteSearch_EmptyResults_MissingDir_AndMissingDb()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var catalog = new FakeSearchCatalogReader { Rows = [] };
        using var service = new SearchSessionService(catalog, batchSize: 10);

        SearchExecutionOutcome empty = await service.ExecuteSearchAsync(Request(), SearchSortMode.Captured, sortDescending: false, ct);
        Assert.Equal(SearchExecutionStatus.Succeeded, empty.Status);
        Assert.Equal(0, empty.TotalHits);
        Assert.False(service.HasMoreItems);
        Assert.Null(await service.LoadNextPageAsync("/archive", ManualSelectionContext.Empty, ct));

        catalog.HasArchive = false;
        SearchExecutionOutcome missingDir = await service.ExecuteSearchAsync(Request(), SearchSortMode.Captured, sortDescending: false, ct);
        Assert.Equal(SearchExecutionStatus.TargetDirectoryMissing, missingDir.Status);

        catalog.HasArchive = true;
        catalog.ThrowOnRead = new FileNotFoundException("picharbor.db missing");
        SearchExecutionOutcome missingDb = await service.ExecuteSearchAsync(Request(), SearchSortMode.Captured, sortDescending: false, ct);
        Assert.Equal(SearchExecutionStatus.DatabaseNotFound, missingDb.Status);
    }

    [Fact]
    public async Task Resort_ReordersHitsAndResetsPagination()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var catalog = new FakeSearchCatalogReader
        {
            Rows =
            [
                Row("2024/a.jpg", "2024-01-01T10:00:00Z", 100),
                Row("2024/b.jpg", "2024-01-02T10:00:00Z", 500)
            ]
        };

        using var service = new SearchSessionService(catalog, batchSize: 1);
        await service.ExecuteSearchAsync(Request(), SearchSortMode.Size, sortDescending: false, ct);
        await service.LoadNextPageAsync("/archive", ManualSelectionContext.Empty, ct);
        Assert.Equal(1, service.LoadedHitIndex);

        service.Resort(SearchSortMode.Size, sortDescending: true);

        Assert.Equal(0, service.LoadedHitIndex);
        Assert.Equal(new[] { "2024/b.jpg", "2024/a.jpg" }, service.CurrentHits.Select(h => h.RelativePath));
    }

    [Fact]
    public async Task ExecuteSearch_CancelledToken_ReturnsCancelled()
    {
        var catalog = new FakeSearchCatalogReader
        {
            Rows = [Row("2024/a.jpg", "2024-01-01T10:00:00Z", 100)]
        };

        using var service = new SearchSessionService(catalog);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        SearchExecutionOutcome outcome = await service.ExecuteSearchAsync(
            Request(),
            SearchSortMode.Captured,
            sortDescending: false,
            externalCt: cts.Token);

        Assert.Equal(SearchExecutionStatus.Cancelled, outcome.Status);
    }

    [Fact]
    public async Task LoadCameraModels_AndManualSelection_DelegateToCatalogReader()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var catalog = new FakeSearchCatalogReader
        {
            Rows =
            [
                Row("2024/a.jpg", "2024-01-01T10:00:00Z", 100, "Nikon Z8"),
                Row("2024/b.jpg", "2024-01-02T10:00:00Z", 100, "Apple iPhone 15")
            ]
        };

        using var service = new SearchSessionService(catalog);
        IReadOnlyList<string> models = await service.LoadCameraModelsAsync("/archive", ct);
        Assert.Equal(new[] { "Apple iPhone 15", "Nikon Z8" }, models);

        var iphone = new IPhoneDeviceRef("UDID-1", "iPhone 15");
        service.AddManualSelections("/archive", ManualSelectionTarget.IPhone, iphone, "pixel-9", new[] { "2024/a.jpg" });
        service.RemoveManualSelections("/archive", ManualSelectionTarget.IPhone, iphone, "pixel-9", new[] { "2024/a.jpg" });

        Assert.Equal(1, catalog.AddCalls);
        Assert.Equal(1, catalog.RemoveCalls);
    }

    private sealed class FakeSearchCatalogReader : ISearchCatalogReader
    {
        public bool HasArchive { get; set; } = true;
        public IReadOnlyList<ManifestSearchRow> Rows { get; set; } = Array.Empty<ManifestSearchRow>();
        public IReadOnlySet<string> GoogleSyncedPaths { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Exception? ThrowOnRead { get; set; }
        public int AddCalls { get; private set; }
        public int RemoveCalls { get; private set; }

        public bool HasArchiveOrCatalog(string archivePath) => HasArchive;

        public IReadOnlyList<ManifestSearchRow> ReadLibrarySearchRows(string archivePath)
        {
            if (ThrowOnRead is not null) throw ThrowOnRead;
            return Rows;
        }

        public IReadOnlyList<ManifestSearchRow> ReadArchiveSearchRows(string archivePath) => Rows;

        public IReadOnlySet<string> GetGooglePhotosSyncedPaths(string archivePath) => GoogleSyncedPaths;

        public void AddManualSelections(
            string archivePath,
            ManualSelectionTarget target,
            IPhoneDeviceRef iphoneDevice,
            string androidDeviceId,
            IReadOnlyList<string> selectionKeys) => AddCalls++;

        public void RemoveManualSelections(
            string archivePath,
            ManualSelectionTarget target,
            IPhoneDeviceRef iphoneDevice,
            string androidDeviceId,
            IReadOnlyList<string> selectionKeys) => RemoveCalls++;
    }
}
