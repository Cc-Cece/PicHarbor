using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;

namespace PicHarbor.AppServices.Search;

/// <summary>
/// Stateful search orchestration: query execution, cancellation, sorting, pagination,
/// camera-model discovery, and manual-selection persistence.
/// </summary>
public sealed class SearchSessionService : IDisposable
{
    /// <summary>Default number of search result items loaded per page.</summary>
    public const int DefaultBatchSize = 1000;

    private readonly ISearchCatalogReader catalogReader;
    private readonly IMediaMetadataProbe? metadataProbe;
    private readonly int batchSize;

    private CancellationTokenSource? activeCts;
    private List<MediaSearchHit> currentHits = new();
    private Dictionary<string, SearchDisplayMeta> displayByPath = new(StringComparer.OrdinalIgnoreCase);
    private List<string> knownCameraModels = new();
    private HashSet<string> livePairKeys = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> liveVideoFullPathByKey = new(StringComparer.OrdinalIgnoreCase);
    private int loadedHitIndex;
    private bool isLoadingMore;

    /// <summary>Creates a search session backed by the given catalog reader and optional metadata probe.</summary>
    public SearchSessionService(
        ISearchCatalogReader catalogReader,
        IMediaMetadataProbe? metadataProbe = null,
        int batchSize = DefaultBatchSize)
    {
        this.catalogReader = catalogReader;
        this.metadataProbe = metadataProbe;
        this.batchSize = batchSize > 0 ? batchSize : DefaultBatchSize;
    }

    /// <summary>Currently matched and sorted hits.</summary>
    public IReadOnlyList<MediaSearchHit> CurrentHits => currentHits;

    /// <summary>Display metadata keyed by relative path for the current search.</summary>
    public IReadOnlyDictionary<string, SearchDisplayMeta> DisplayByPath => displayByPath;

    /// <summary>Distinct camera models discovered for the current archive.</summary>
    public IReadOnlyList<string> KnownCameraModels => knownCameraModels;

    /// <summary>Number of hits already projected into pages.</summary>
    public int LoadedHitIndex => loadedHitIndex;

    /// <summary>Whether a page load is currently in flight.</summary>
    public bool IsLoadingMore => isLoadingMore;

    /// <summary>Whether additional unloaded hits remain.</summary>
    public bool HasMoreItems => loadedHitIndex < currentHits.Count;

    /// <summary>Cancellation token for the current search generation (cancelled on new search or resort).</summary>
    public CancellationToken ActiveCancellationToken => activeCts?.Token ?? CancellationToken.None;

    /// <summary>Returns whether the given key belongs to a Live Photo pair in the current result set.</summary>
    public bool IsLivePhotoRelativePath(string relativePath) => livePairKeys.Contains(relativePath);

    /// <summary>Returns the resolved companion video path for a Live Photo image key, if available.</summary>
    public string? GetLiveVideoFullPath(string relativePath)
    {
        liveVideoFullPathByKey.TryGetValue(relativePath, out string? path);
        return path;
    }

    /// <summary>Clears cached camera models (e.g. when the archive path becomes empty).</summary>
    public void ClearCameraModels()
    {
        knownCameraModels = new List<string>();
    }

    /// <summary>Cancels any active search, executes the query, sorts hits, and resets pagination.</summary>
    public async Task<SearchExecutionOutcome> ExecuteSearchAsync(
        SearchQueryRequest request,
        SearchSortMode sortMode,
        bool sortDescending,
        CancellationToken externalCt = default)
    {
        if (!catalogReader.HasArchiveOrCatalog(request.ArchivePath))
        {
            ResetResults();
            return new SearchExecutionOutcome(SearchExecutionStatus.TargetDirectoryMissing, 0, knownCameraModels);
        }

        CancellationToken ct = ResetCancellationToken(externalCt);

        try
        {
            SearchQuerySnapshot snapshot = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                IReadOnlyList<ManifestSearchRow> rows = catalogReader.ReadLibrarySearchRows(request.ArchivePath);
                ct.ThrowIfCancellationRequested();
                return SearchQueryService.ExecuteQuery(rows, request, metadataProbe);
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            SearchQueryService.SortHits(snapshot.Hits, snapshot.DisplayByPath, sortMode, sortDescending);

            displayByPath = snapshot.DisplayByPath;
            knownCameraModels = snapshot.CameraModels;
            livePairKeys = snapshot.LivePairKeys;
            liveVideoFullPathByKey = snapshot.LiveVideoFullPathByKey;
            currentHits = snapshot.Hits;
            loadedHitIndex = 0;

            return new SearchExecutionOutcome(
                SearchExecutionStatus.Succeeded,
                currentHits.Count,
                knownCameraModels);
        }
        catch (OperationCanceledException)
        {
            return new SearchExecutionOutcome(SearchExecutionStatus.Cancelled, currentHits.Count, knownCameraModels);
        }
        catch (FileNotFoundException)
        {
            ResetResults();
            return new SearchExecutionOutcome(SearchExecutionStatus.DatabaseNotFound, 0, knownCameraModels);
        }
        catch (Exception ex)
        {
            return new SearchExecutionOutcome(SearchExecutionStatus.Failed, 0, knownCameraModels, ex.Message);
        }
    }

    /// <summary>Loads the next page of projected result items, or returns <see langword="null"/> if exhausted or cancelled.</summary>
    public async Task<SearchPageResult?> LoadNextPageAsync(
        string archivePath,
        ManualSelectionContext manualSelection,
        CancellationToken externalCt = default)
    {
        if (isLoadingMore || currentHits.Count == 0 || loadedHitIndex >= currentHits.Count)
        {
            return null;
        }

        isLoadingMore = true;
        CancellationToken activeToken = activeCts?.Token ?? CancellationToken.None;
        using CancellationTokenSource? linked = externalCt.CanBeCanceled && activeToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(activeToken, externalCt)
            : null;
        CancellationToken ct = linked?.Token ?? (externalCt.CanBeCanceled ? externalCt : activeToken);

        try
        {
            int countToTake = Math.Min(currentHits.Count - loadedHitIndex, batchSize);
            int startIndex = loadedHitIndex;
            List<MediaSearchHit> hitsRef = currentHits;
            Dictionary<string, SearchDisplayMeta> displayRef = displayByPath;

            IReadOnlySet<string> googleSyncedSet = catalogReader.GetGooglePhotosSyncedPaths(archivePath);

            List<SearchResultItemModel> pageItems = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return SearchQueryService.BuildPageItems(
                    hitsRef,
                    startIndex,
                    countToTake,
                    archivePath,
                    displayRef,
                    manualSelection,
                    googleSyncedSet,
                    metadataProbe);
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            loadedHitIndex += countToTake;
            return new SearchPageResult(
                pageItems,
                currentHits.Count,
                loadedHitIndex,
                loadedHitIndex < currentHits.Count);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            isLoadingMore = false;
        }
    }

    /// <summary>Re-sorts the current hit list and resets pagination to the first page.</summary>
    public void Resort(SearchSortMode sortMode, bool sortDescending)
    {
        ResetCancellationToken(CancellationToken.None);
        SearchQueryService.SortHits(currentHits, displayByPath, sortMode, sortDescending);
        loadedHitIndex = 0;
    }

    /// <summary>Loads distinct camera models from the archive journal.</summary>
    public async Task<IReadOnlyList<string>> LoadCameraModelsAsync(string archivePath, CancellationToken ct = default)
    {
        if (!catalogReader.HasArchiveOrCatalog(archivePath))
        {
            return knownCameraModels;
        }

        List<string> models = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<ManifestSearchRow> rows = catalogReader.ReadArchiveSearchRows(archivePath);
            return SearchQueryService.ExtractDistinctCameraModels(rows);
        }, ct).ConfigureAwait(false);

        knownCameraModels = models;
        return knownCameraModels;
    }

    /// <summary>Persists manual selection additions for the given target.</summary>
    public void AddManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys)
    {
        catalogReader.AddManualSelections(archivePath, target, iphoneDevice, androidDeviceId, selectionKeys);
    }

    /// <summary>Persists manual selection removals for the given target.</summary>
    public void RemoveManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys)
    {
        catalogReader.RemoveManualSelections(archivePath, target, iphoneDevice, androidDeviceId, selectionKeys);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        activeCts?.Cancel();
        activeCts?.Dispose();
        activeCts = null;
    }

    private void ResetResults()
    {
        currentHits = new List<MediaSearchHit>();
        loadedHitIndex = 0;
    }

    private CancellationToken ResetCancellationToken(CancellationToken externalCt)
    {
        activeCts?.Cancel();
        activeCts?.Dispose();
        activeCts = externalCt.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCt)
            : new CancellationTokenSource();
        return activeCts.Token;
    }
}
