using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Search;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public partial class MediaSearchResultItem : ObservableObject
{
    public string RelativePath { get; set; } = string.Empty;
    public bool IsOffline { get; set; }
    public string? MediaId { get; set; }
    public string SelectionKey => MediaId is null ? RelativePath.Replace('\\', '/') : "#media/" + MediaId;
    public string FullPath { get; set; } = string.Empty;
    public string CapturedAt { get; set; } = string.Empty;
    public string SizeText { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string MediaTypeIcon { get; set; } = "🖼️";
    public string CameraModel { get; set; } = string.Empty;
    public string GpsCoordinates { get; set; } = string.Empty;
    public bool HasThumbnail { get; set; } = false;
    public bool IsVideo { get; set; }
    public bool IsLivePhoto { get; set; } = false;
    public int PixelWidth { get; set; } = 0;
    public int PixelHeight { get; set; } = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThumbnailLoaded))]
    private ImageSource? thumbnailImage;

    public bool IsThumbnailLoaded => ThumbnailImage is not null;

    [ObservableProperty]
    private bool isManualSelected = false;

    [ObservableProperty]
    private bool isManualSelectedForIPhone = false;

    [ObservableProperty]
    private bool isManualSelectedForAndroid = false;

    [ObservableProperty]
    private bool isManualSelectedForGooglePhotos = false;

    [ObservableProperty]
    private bool isSyncedToGooglePhotos = false;

    public string FileName => Path.GetFileName(RelativePath) + (IsOffline ? " (" + App.GetString("LibraryOffline", "离线") + ")" : "");

    public string FormatUpper
    {
        get
        {
            if (IsLivePhoto) return "LIVE";
            string ext = Path.GetExtension(RelativePath).TrimStart('.').ToUpperInvariant();
            return string.IsNullOrEmpty(ext) ? (IsVideo ? "MP4" : "JPG") : ext;
        }
    }

    public string DisplayCapturedAt
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CapturedAt)) return "—";
            if (DateTime.TryParse(CapturedAt, out var dt))
            {
                return dt.ToString("yyyy-MM-dd HH:mm");
            }
            return CapturedAt.Replace('T', ' ');
        }
    }

    internal static MediaSearchResultItem FromModel(SearchResultItemModel model) => new()
    {
        RelativePath = model.RelativePath,
        MediaId = model.MediaId,
        IsOffline = model.IsOffline,
        FullPath = model.FullPath,
        CapturedAt = model.CapturedAt,
        SizeText = model.SizeText,
        MediaType = model.MediaType,
        MediaTypeIcon = model.MediaTypeIcon,
        CameraModel = model.CameraModel,
        GpsCoordinates = model.GpsCoordinates,
        HasThumbnail = model.HasThumbnail,
        IsVideo = model.IsVideo,
        IsLivePhoto = model.IsLivePhoto,
        PixelWidth = model.PixelWidth,
        PixelHeight = model.PixelHeight,
        IsManualSelectedForIPhone = model.IsManualSelectedForIPhone,
        IsManualSelectedForAndroid = model.IsManualSelectedForAndroid,
        IsManualSelectedForGooglePhotos = model.IsManualSelectedForGooglePhotos,
        IsSyncedToGooglePhotos = model.IsSyncedToGooglePhotos
    };
}

public partial class GalleryRow : ObservableObject
{
    public ObservableCollection<MediaSearchResultItem> Items { get; set; } = new();
}

public partial class SearchViewModel : ObservableObject
{
    private readonly SearchSessionService session;
    private readonly IThumbnailService thumbnailService;
    private readonly IUiDispatcher uiDispatcher;

    private Dictionary<string, (string Camera, string Gps)> displayByPath = new(StringComparer.OrdinalIgnoreCase);
    private string allCamerasLabel = "";
    private bool suppressSort;
    private bool resortRequested;
    private bool suppressFilterSearch;

    public event EventHandler? HitsUpdated;
    public IReadOnlyList<MediaSearchHit> GetCurrentHits() => session.CurrentHits;
    public IReadOnlyDictionary<string, (string Camera, string Gps)> GetDisplayMeta() => displayByPath;

    public IPhoneSyncViewModel? IPhoneSyncVM { get; set; }
    public AndroidSyncViewModel? AndroidSyncVM { get; set; }
    public GooglePhotosSyncViewModel? GooglePhotosVM { get; set; }

    public ObservableCollection<string> CameraModels { get; } = new();

    public ObservableCollection<string> SortModeLabels { get; } = new();

    public SearchViewModel()
        : this(SearchServiceFactory.Create(), WpfUiDispatcher.Instance)
    {
    }

    private SearchViewModel((SearchSessionService Session, IThumbnailService Thumbnails) services, IUiDispatcher uiDispatcher)
    {
        session = services.Session;
        thumbnailService = services.Thumbnails;
        this.uiDispatcher = uiDispatcher;

        RefreshSortLabels();
        RefreshCameraModelItems(session.KnownCameraModels);
        RefreshPlaybackLabel();
        _ = LoadCameraModelsAsync();
    }

    public void OnLanguageChanged()
    {
        RefreshSortLabels();
        RefreshFilterLabels();
        RefreshCameraModelItems(session.KnownCameraModels);
        RefreshPlaybackLabel();
        OnPropertyChanged(nameof(ApplyFilterButtonText));
        OnPropertyChanged(nameof(CategoryPendingTransferLabel));
        RefreshSearchSummary();
    }

    private string searchSummaryKey = "";
    private object[] searchSummaryArgs = Array.Empty<object>();

    private void SetSearchSummary(string key, string fallback, params object[] args)
    {
        searchSummaryKey = key;
        searchSummaryArgs = args;
        SearchSummaryText = FormatSearchSummary(key, fallback, args);
    }

    private void RefreshSearchSummary()
    {
        if (string.IsNullOrEmpty(searchSummaryKey))
        {
            return;
        }

        SearchSummaryText = FormatSearchSummary(searchSummaryKey, SearchSummaryText, searchSummaryArgs);
    }

    private static string FormatSearchSummary(string key, string fallback, object[] args)
    {
        string template = App.GetString(key, fallback);
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    private void RefreshFilterLabels()
    {
        int typeIndex = SelectedTypeIndex is >= 0 and <= 4 ? SelectedTypeIndex : 0;
        int dateIndex = SelectedDatePresetIndex is >= 0 and <= 5 ? SelectedDatePresetIndex : 0;
        suppressFilterSearch = true;
        UiLists.Replace(
            FilterTypeLabels,
            App.GetString("FilterAllTypes", "全部类型"),
            App.GetString("FilterPhotos", "照片"),
            App.GetString("FilterVideos", "视频"),
            App.GetString("FilterLivePhotos", "实况照片"),
            App.GetString("FilterScreenshots", "截屏"));
        UiLists.Replace(
            DatePresetLabels,
            App.GetString("DatePresetAll", "全部时间"),
            App.GetString("DatePresetThisYear", "本年"),
            App.GetString("DatePresetLastYear", "去年"),
            App.GetString("DatePreset90", "近90天"),
            App.GetString("DatePreset30", "近30天"),
            App.GetString("DatePresetCustom", "自定义..."));
        SelectedTypeIndex = typeIndex;
        SelectedDatePresetIndex = dateIndex;
        suppressFilterSearch = false;
    }

    [ObservableProperty]
    private string archivePath = MainViewModel.DefaultArchivePath;

    [ObservableProperty]
    private DateTime? filterFromDate;

    [ObservableProperty]
    private DateTime? filterToDate;

    [ObservableProperty]
    private string filterFrom = "";

    [ObservableProperty]
    private string filterTo = "";

    partial void OnFilterFromDateChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? "";
        if (filterFrom != formatted)
        {
            FilterFrom = formatted;
        }
    }

    partial void OnFilterToDateChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? "";
        if (filterTo != formatted)
        {
            FilterTo = formatted;
        }
    }

    partial void OnFilterFromChanged(string value)
    {
        if (DateTime.TryParse(value, out var dt))
        {
            if (filterFromDate != dt.Date) filterFromDate = dt.Date;
        }
        else if (string.IsNullOrWhiteSpace(value) && filterFromDate != null)
        {
            filterFromDate = null;
        }
    }

    partial void OnFilterToChanged(string value)
    {
        if (DateTime.TryParse(value, out var dt))
        {
            if (filterToDate != dt.Date) filterToDate = dt.Date;
        }
        else if (string.IsNullOrWhiteSpace(value) && filterToDate != null)
        {
            filterToDate = null;
        }
    }

    [RelayCommand]
    private void SetDatePresetLast30Days()
    {
        FilterToDate = DateTime.Today;
        FilterFromDate = DateTime.Today.AddDays(-30);
    }

    [RelayCommand]
    private void SetDatePresetLast90Days()
    {
        FilterToDate = DateTime.Today;
        FilterFromDate = DateTime.Today.AddDays(-90);
    }

    [RelayCommand]
    private void SetDatePresetLast1Year()
    {
        FilterToDate = DateTime.Today;
        FilterFromDate = DateTime.Today.AddYears(-1);
    }

    [RelayCommand]
    private void SetDatePresetThisYear()
    {
        FilterToDate = DateTime.Today;
        FilterFromDate = new DateTime(DateTime.Today.Year, 1, 1);
    }

    [RelayCommand]
    private void ClearDateRange()
    {
        FilterFromDate = null;
        FilterToDate = null;
        FilterFrom = "";
        FilterTo = "";
    }

    public ObservableCollection<string> FilterTypeLabels { get; } = new()
    {
        "全部类型",
        "照片",
        "视频",
        "实况照片",
        "截屏"
    };

    [ObservableProperty]
    private int selectedTypeIndex = 0;

    partial void OnSelectedTypeIndexChanged(int value)
    {
        if (suppressFilterSearch) return;
        SelectedType = value switch
        {
            1 => "photo (照片)",
            2 => "video (视频)",
            3 => "live (实况照片)",
            4 => "screenshot (截图)",
            _ => "All (全部)"
        };
    }

    public ObservableCollection<string> DatePresetLabels { get; } = new()
    {
        "全部时间",
        "本年",
        "去年",
        "近90天",
        "近30天",
        "自定义..."
    };

    [ObservableProperty]
    private int selectedDatePresetIndex = 0;

    public bool IsCustomDateRangeVisible => SelectedDatePresetIndex == 5;

    partial void OnSelectedDatePresetIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsCustomDateRangeVisible));
        if (suppressFilterSearch) return;

        suppressFilterSearch = true;
        var range = SearchQueryService.ComputeDatePresetRange((SearchDatePreset)value, DateOnly.FromDateTime(DateTime.Today));
        if (range.HasValue)
        {
            if (range.Value.From is null && range.Value.To is null)
            {
                ClearDateRange();
            }
            else
            {
                FilterToDate = range.Value.To?.ToDateTime(TimeOnly.MinValue);
                FilterFromDate = range.Value.From?.ToDateTime(TimeOnly.MinValue);
            }
        }
        suppressFilterSearch = false;
    }

    [ObservableProperty]
    private string selectedType = "All (全部)";

    partial void OnSelectedTypeChanged(string value)
    {
    }

    [ObservableProperty]
    private int selectedViewCategory = 0;

    public bool IsCategoryAll
    {
        get => SelectedViewCategory == 0;
        set { if (value) SelectedViewCategory = 0; }
    }

    public bool IsCategoryVideoOnly
    {
        get => SelectedViewCategory == 1;
        set { if (value) SelectedViewCategory = 1; }
    }

    public bool IsCategoryVideo
    {
        get => SelectedViewCategory == 1;
        set { if (value) SelectedViewCategory = 1; }
    }

    public bool IsCategoryPhotoAndLive
    {
        get => SelectedViewCategory == 2 || SelectedViewCategory == 5;
        set { if (value) SelectedViewCategory = 5; }
    }

    public bool IsCategoryPhotoOnly
    {
        get => SelectedViewCategory == 5;
        set { if (value) SelectedViewCategory = 5; }
    }

    public bool IsCategoryLivePhoto
    {
        get => SelectedViewCategory == 6;
        set { if (value) SelectedViewCategory = 6; }
    }

    public bool IsCategoryWatchFolder
    {
        get => SelectedViewCategory == 7;
        set { if (value) SelectedViewCategory = 7; }
    }

    public bool IsCategoryScreenshot
    {
        get => SelectedViewCategory == 3;
        set { if (value) SelectedViewCategory = 3; }
    }

    public bool IsCategoryPending
    {
        get => SelectedViewCategory == 4;
        set { if (value) SelectedViewCategory = 4; }
    }

    public bool IsCategoryManual
    {
        get => SelectedViewCategory == 4;
        set { if (value) SelectedViewCategory = 4; }
    }

    public bool IsCategoryExport
    {
        get => SelectedViewCategory == 4;
        set { if (value) SelectedViewCategory = 4; }
    }

    public string CategoryPendingTransferLabel
    {
        get
        {
            int count = IPhoneSyncVM?.ManualSelectedItems?.Count ?? 0;
            return count > 0
                ? string.Format(App.GetString("FmtPendingList", "待传列表 ({0})"), count)
                : App.GetString("PendingList", "待传列表");
        }
    }

    public void NotifyManualSelectionsChanged()
    {
        OnPropertyChanged(nameof(CategoryPendingTransferLabel));
        if (SelectedViewCategory == 4)
        {
            _ = SearchAsync();
        }
    }

    partial void OnSelectedViewCategoryChanged(int value)
    {
        OnPropertyChanged(nameof(IsCategoryAll));
        OnPropertyChanged(nameof(IsCategoryVideoOnly));
        OnPropertyChanged(nameof(IsCategoryVideo));
        OnPropertyChanged(nameof(IsCategoryPhotoAndLive));
        OnPropertyChanged(nameof(IsCategoryPhotoOnly));
        OnPropertyChanged(nameof(IsCategoryLivePhoto));
        OnPropertyChanged(nameof(IsCategoryWatchFolder));
        OnPropertyChanged(nameof(IsCategoryScreenshot));
        OnPropertyChanged(nameof(IsCategoryPending));
        OnPropertyChanged(nameof(IsCategoryManual));
        OnPropertyChanged(nameof(IsCategoryExport));
        OnPropertyChanged(nameof(CategoryPendingTransferLabel));

        if (!suppressFilterSearch)
        {
            _ = SearchAsync();
        }
    }

    [ObservableProperty]
    private string cameraFilter = "";

    [ObservableProperty]
    private int cameraInputMode;

    [ObservableProperty]
    private string selectedCameraModel = "";

    partial void OnSelectedCameraModelChanged(string value)
    {
    }

    [ObservableProperty]
    private string cameraKeyword = "";

    public bool IsCameraPickMode
    {
        get => CameraInputMode == 0;
        set
        {
            if (value) CameraInputMode = 0;
        }
    }

    public bool IsCameraKeywordMode
    {
        get => CameraInputMode == 1;
        set
        {
            if (value) CameraInputMode = 1;
        }
    }

    partial void OnCameraInputModeChanged(int value)
    {
        if (value is not 0 and not 1)
        {
            CameraInputMode = 0;
            return;
        }

        OnPropertyChanged(nameof(IsCameraPickMode));
        OnPropertyChanged(nameof(IsCameraKeywordMode));
    }

    partial void OnArchivePathChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            session.ClearCameraModels();
            RefreshCameraModelItems(session.KnownCameraModels);
            return;
        }

        _ = LoadCameraModelsAsync();
    }

    [ObservableProperty]
    private int sortModeIndex;

    [ObservableProperty]
    private bool sortDescending = true;

    public string SortDirectionText => SortDescending
        ? App.GetString("SortDescending", "降序")
        : App.GetString("SortAscending", "升序");

    partial void OnSortModeIndexChanged(int value)
    {
        if (suppressSort) return;

        if (value is < 0 or > 4)
        {
            suppressSort = true;
            SortModeIndex = 0;
            suppressSort = false;
            return;
        }

        RequestResort();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SortDirectionText));
        if (!suppressSort)
        {
            RequestResort();
        }
    }

    [RelayCommand]
    private void ToggleSortDirection()
    {
        SortDescending = !SortDescending;
    }

    [ObservableProperty]
    private string searchText = "";

    partial void OnSearchTextChanged(string value)
    {
        if (FileNameFilter != value)
        {
            FileNameFilter = value;
        }
    }

    [RelayCommand]
    public async Task ApplyFiltersAsync()
    {
        await SearchAsync();
    }

    [ObservableProperty]
    private string fileNameFilter = "";

    partial void OnFileNameFilterChanged(string value)
    {
        if (SearchText != value)
        {
            SearchText = value;
        }
    }

    [RelayCommand]
    private void ClearAllFilters()
    {
        suppressFilterSearch = true;
        SearchText = "";
        FileNameFilter = "";
        SelectedTypeIndex = 0;
        SelectedType = "All (全部)";
        SelectedDatePresetIndex = 0;
        ClearDateRange();
        SelectedCameraModel = allCamerasLabel;
        CameraKeyword = "";
        SelectedViewCategory = 0;
        suppressFilterSearch = false;
        _ = SearchAsync();
    }

    [ObservableProperty]
    private bool hasGpsOnly = false;

    [ObservableProperty]
    private bool includeHeic = true;

    [ObservableProperty]
    private bool isTableView = false;

    partial void OnIsTableViewChanged(bool value)
    {
        OnPropertyChanged(nameof(CanLoadMoreInTableView));
    }

    [ObservableProperty]
    private bool isGalleryView = true;

    [ObservableProperty]
    private string searchSummaryText = "";

    [ObservableProperty]
    private bool isSearching = false;

    partial void OnIsSearchingChanged(bool value)
    {
        OnPropertyChanged(nameof(ApplyFilterButtonText));
    }

    public string ApplyFilterButtonText => IsSearching
        ? App.GetString("SearchFiltering", "正在筛选...")
        : App.GetString("SearchApplyFilter", "应用筛选");

    [ObservableProperty]
    private bool isPreviewOpen = false;

    [ObservableProperty]
    private MediaSearchResultItem? previewItem;

    [ObservableProperty]
    private int previewIndex = -1;

    [ObservableProperty]
    private ImageSource? previewImageSource;

    [ObservableProperty]
    private bool isPreviewVideo;

    [ObservableProperty]
    private string previewVideoPath = "";

    [ObservableProperty]
    private bool isPreviewPlaying;

    [ObservableProperty]
    private bool isPreviewVideoFailed;

    [ObservableProperty]
    private string previewStatusText = "";

    [ObservableProperty]
    private string previewPlaybackLabel = "播放";

    [ObservableProperty]
    private string previewDetailsText = "";

    [ObservableProperty]
    private bool hasPrevItem = false;

    [ObservableProperty]
    private bool hasNextItem = false;

    public ObservableCollection<string> MediaTypes { get; } = new()
    {
        "All (全部)",
        "photo (照片)",
        "video (视频)",
        "screenshot (截图)",
        "other (其他)"
    };

    [ObservableProperty]
    private ObservableCollection<MediaSearchResultItem> searchResults = new();

    [ObservableProperty]
    private ObservableCollection<GalleryRow> galleryRows = new();

    [ObservableProperty]
    private bool hasMoreItems = false;

    [ObservableProperty]
    private bool showAppleCodecNotice;

    partial void OnHasMoreItemsChanged(bool value)
    {
        OnPropertyChanged(nameof(CanLoadMoreInTableView));
    }

    public bool CanLoadMoreInTableView => IsTableView && HasMoreItems;

    public bool IsLivePhotoRelativePath(string relativePath) =>
        session.IsLivePhotoRelativePath(relativePath);

    public string? GetLiveVideoFullPath(string relativePath) =>
        session.GetLiveVideoFullPath(relativePath);

    [RelayCommand]
    private async Task SearchAsync()
    {
        var category = (SearchViewCategory)SelectedViewCategory;
        HashSet<string>? pendingSet = null;
        if (category == SearchViewCategory.PendingTransfer)
        {
            pendingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var s1 = IPhoneSyncVM?.GetManualSelectionPathsSet();
            var s2 = AndroidSyncVM?.GetManualSelectionPathsSet();
            var s3 = GooglePhotosVM?.GetManualSelectionPathsSet();
            if (s1 != null) foreach (var p in s1) pendingSet.Add(p);
            if (s2 != null) foreach (var p in s2) pendingSet.Add(p);
            if (s3 != null) foreach (var p in s3) pendingSet.Add(p);
        }

        var request = new SearchQueryRequest(
            ArchivePath: ArchivePath,
            FromDate: FilterFrom,
            ToDate: FilterTo,
            SelectedType: "All (全部)",
            CameraFilter: ResolveCameraFilter(),
            HasGpsOnly: HasGpsOnly,
            IncludeHeic: IncludeHeic,
            FileNameKeyword: FileNameFilter,
            Category: category,
            PendingSelectionKeys: pendingSet);

        IsSearching = true;
        SetSearchSummary("SearchSearching", "正在检索 SQLite 数据库...");

        try
        {
            SearchExecutionOutcome outcome = await session.ExecuteSearchAsync(
                request,
                (SearchSortMode)SortModeIndex,
                SortDescending);

            switch (outcome.Status)
            {
                case SearchExecutionStatus.TargetDirectoryMissing:
                    SetSearchSummary("MsgTargetDirNotExist", "目标归档路径不存在");
                    SearchResults = new();
                    GalleryRows = new();
                    HasMoreItems = false;
                    return;

                case SearchExecutionStatus.DatabaseNotFound:
                    SetSearchSummary("SearchNoDatabase", "尚未发现 SQLite 归档数据库 (picharbor.db)。");
                    SearchResults = new();
                    GalleryRows = new();
                    HasMoreItems = false;
                    return;

                case SearchExecutionStatus.Cancelled:
                    return;

                case SearchExecutionStatus.Failed:
                    Debug.WriteLine($"Search error: {outcome.ErrorMessage}");
                    SetSearchSummary("FmtSearchError", "检索错误: {0}", outcome.ErrorMessage ?? "");
                    HasMoreItems = false;
                    return;

                case SearchExecutionStatus.Succeeded:
                    SyncDisplayMetaCache();
                    RefreshCameraModelItems(outcome.CameraModels);
                    SearchResults = new ObservableCollection<MediaSearchResultItem>();
                    GalleryRows = new ObservableCollection<GalleryRow>();
                    HasMoreItems = outcome.TotalHits > 0;
                    SetSearchSummary("FmtSearchMatched", "检索成功：共匹配 {0:N0} 项", outcome.TotalHits);
                    HitsUpdated?.Invoke(this, EventArgs.Empty);

                    if (outcome.TotalHits == 0)
                    {
                        SetSearchSummary("SearchMatchedZero", "检索成功：共匹配 0 项");
                        HasMoreItems = false;
                        HitsUpdated?.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        await LoadMoreItemsAsync();
                    }
                    break;
            }
        }
        finally
        {
            await uiDispatcher.InvokeAsync(() => IsSearching = false);
        }
    }

    [RelayCommand]
    public async Task LoadMoreItemsAsync()
    {
        if (session.IsLoadingMore || !session.HasMoreItems)
        {
            HasMoreItems = session.HasMoreItems;
            return;
        }

        CancellationToken ct = session.ActiveCancellationToken;
        var manualSelection = new ManualSelectionContext(
            IPhoneSyncVM?.GetManualSelectionPathsSet() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AndroidSyncVM?.GetManualSelectionPathsSet() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            GooglePhotosVM?.GetManualSelectionPathsSet() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        try
        {
            SearchPageResult? page = await session.LoadNextPageAsync(ArchivePath, manualSelection);
            if (page is null)
            {
                HasMoreItems = session.HasMoreItems;
                return;
            }

            List<MediaSearchResultItem> newItems = page.Items.Select(MediaSearchResultItem.FromModel).ToList();
            var newGridRows = new List<GalleryRow>();
            const int itemsPerRow = 5;
            for (int i = 0; i < newItems.Count; i += itemsPerRow)
            {
                var gRow = new GalleryRow();
                for (int j = i; j < Math.Min(i + itemsPerRow, newItems.Count); j++)
                {
                    gRow.Items.Add(newItems[j]);
                }
                newGridRows.Add(gRow);
            }

            await uiDispatcher.InvokeAsync(() =>
            {
                foreach (var item in newItems) SearchResults.Add(item);
                foreach (var gRow in newGridRows) GalleryRows.Add(gRow);
                HasMoreItems = page.HasMoreItems;
                SetSearchSummary(
                    page.HasMoreItems ? "FmtSearchMatched" : "FmtSearchMatchedAll",
                    page.HasMoreItems ? "检索成功：共匹配 {0:N0} 项" : "检索成功：共匹配 {0:N0} 项 (已全加载)",
                    page.TotalHits);
            });

            _ = LoadThumbnailsInBackgroundAsync(newItems, ct);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LoadMoreItems error: {ex.Message}");
        }
        finally
        {
            if (resortRequested)
            {
                resortRequested = false;
                _ = ResortAndReloadAsync();
            }
        }
    }

    private void RequestResort()
    {
        if (session.CurrentHits.Count == 0) return;

        if (session.IsLoadingMore)
        {
            resortRequested = true;
            return;
        }

        _ = ResortAndReloadAsync();
    }

    private async Task ResortAndReloadAsync()
    {
        session.Resort((SearchSortMode)SortModeIndex, SortDescending);
        SearchResults = new ObservableCollection<MediaSearchResultItem>();
        GalleryRows = new ObservableCollection<GalleryRow>();
        HasMoreItems = session.HasMoreItems;
        HitsUpdated?.Invoke(this, EventArgs.Empty);
        if (HasMoreItems)
        {
            await LoadMoreItemsAsync();
        }
    }

    private void SyncDisplayMetaCache()
    {
        var copy = new Dictionary<string, (string Camera, string Gps)>(session.DisplayByPath.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in session.DisplayByPath)
        {
            copy[kv.Key] = (kv.Value.Camera, kv.Value.Gps);
        }
        displayByPath = copy;
    }

    private void RefreshSortLabels()
    {
        suppressSort = true;
        int selected = SortModeIndex is >= 0 and <= 4 ? SortModeIndex : 0;
        SortModeLabels.Clear();
        SortModeLabels.Add(App.GetString("SortByCaptured", "拍摄时间"));
        SortModeLabels.Add(App.GetString("SortByName", "文件名"));
        SortModeLabels.Add(App.GetString("SortBySize", "文件大小"));
        SortModeLabels.Add(App.GetString("SortByType", "媒体类型"));
        SortModeLabels.Add(App.GetString("SortByCamera", "拍摄型号"));
        SortModeIndex = selected;
        suppressSort = false;
        OnPropertyChanged(nameof(SortDirectionText));
    }

    private async Task LoadThumbnailsInBackgroundAsync(List<MediaSearchResultItem> items, CancellationToken ct)
    {
        var targetItems = items.Where(x => x.HasThumbnail && x.ThumbnailImage is null).ToList();
        if (targetItems.Count == 0) return;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 6),
            CancellationToken = ct
        };

        try
        {
            await Parallel.ForEachAsync(targetItems, parallelOptions, async (item, token) =>
            {
                if (token.IsCancellationRequested) return;

                object? decoded = await thumbnailService.LoadThumbnailAsync(item.FullPath, item.IsVideo, 200, token).ConfigureAwait(false);
                if (decoded is ImageSource thumb && !token.IsCancellationRequested && Application.Current is not null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        item.ThumbnailImage = thumb;
                    }, System.Windows.Threading.DispatcherPriority.Background);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    private void OpenPreview(MediaSearchResultItem? item)
    {
        if (item is null)
        {
            if (SearchResults.Count > 0) item = SearchResults[0];
            else return;
        }
        int idx = SearchResults.IndexOf(item);
        if (idx < 0) idx = 0;
        SetPreviewIndex(idx);
    }

    [RelayCommand]
    public void PlayLiveVideo(MediaSearchResultItem? item)
    {
        if (item is null) return;
        string? videoPath = item.IsVideo ? item.FullPath : ImageDimensionHelper.FindLivePhotoVideo(item.FullPath);
        if (!string.IsNullOrEmpty(videoPath) && File.Exists(videoPath))
        {
            var match = SearchResults.FirstOrDefault(x => string.Equals(x.FullPath, videoPath, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                OpenPreview(match);
                return;
            }

            int idx = SearchResults.IndexOf(item);
            PreviewIndex = idx >= 0 ? idx : 0;
            PreviewItem = item;
            IsPreviewOpen = true;
            IsPreviewVideo = true;
            PreviewVideoPath = videoPath;
            PreviewImageSource = item.ThumbnailImage;
            PreviewDetailsText = string.Format(
                App.GetString("FmtPreviewDetailsVideo", "{0} (实况动图) | 拍摄时间: {1}"),
                Path.GetFileName(videoPath), item.CapturedAt);
            IsPreviewVideoFailed = false;
            PreviewStatusText = "";
            IsPreviewPlaying = false;
        }
    }

    [RelayCommand]
    private void ClosePreview()
    {
        IsPreviewOpen = false;
        IsPreviewVideo = false;
        PreviewVideoPath = "";
        IsPreviewPlaying = false;
        IsPreviewVideoFailed = false;
        PreviewStatusText = "";
        PreviewItem = null;
        PreviewImageSource = null;
    }

    [RelayCommand]
    private void PrevPreview()
    {
        if (PreviewIndex > 0)
        {
            SetPreviewIndex(PreviewIndex - 1);
        }
    }

    [RelayCommand]
    private void NextPreview()
    {
        if (PreviewIndex < SearchResults.Count - 1)
        {
            SetPreviewIndex(PreviewIndex + 1);
        }
    }

    private void SetPreviewIndex(int index)
    {
        if (index < 0 || index >= SearchResults.Count) return;

        PreviewIndex = index;
        MediaSearchResultItem item = SearchResults[index];
        PreviewItem = item;
        IsPreviewOpen = true;

        HasPrevItem = index > 0;
        HasNextItem = index < SearchResults.Count - 1;

        PreviewDetailsText = string.Format(
            App.GetString("FmtPreviewDetailsMedia", "{0} | 拍摄时间: {1} | 大小: {2}"),
            item.RelativePath, item.CapturedAt, item.SizeText);
        IsPreviewVideoFailed = false;
        PreviewStatusText = "";
        IsPreviewPlaying = false;

        if (item.IsVideo)
        {
            PreviewImageSource = item.ThumbnailImage;
            PreviewVideoPath = File.Exists(item.FullPath) ? item.FullPath : "";
            IsPreviewVideo = true;
            if (string.IsNullOrEmpty(PreviewVideoPath))
            {
                IsPreviewVideoFailed = true;
                PreviewStatusText = App.GetString("PreviewVideoMissing", "找不到视频文件。");
            }
            else
            {
                _ = UpgradeVideoPosterAsync(item, index);
            }

            return;
        }

        IsPreviewVideo = false;
        PreviewVideoPath = "";

        if (File.Exists(item.FullPath))
        {
            try
            {
                using var stream = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.EndInit();
                bitmap.Freeze();
                PreviewImageSource = bitmap;
            }
            catch
            {
                PreviewImageSource = item.ThumbnailImage;
            }
        }
        else
        {
            PreviewImageSource = item.ThumbnailImage;
        }
    }

    [RelayCommand]
    private void OpenFolder(MediaSearchResultItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(ArchivePath)) return;

        string fullPath = item.FullPath;
        if (File.Exists(fullPath))
        {
            try
            {
                Process.Start("explorer.exe", $"/select,\"{fullPath}\"");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OpenFolder error: {ex.Message}");
            }
        }
    }

    public void PreviewFilePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath)) return;
        var match = SearchResults.FirstOrDefault(x => string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            OpenPreview(match);
            return;
        }

        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        bool isVid = ext is ".mp4" or ".mov" or ".mkv" or ".avi" or ".wmv";
        var tempItem = new MediaSearchResultItem
        {
            FullPath = fullPath,
            RelativePath = Path.GetFileName(fullPath),
            CapturedAt = File.GetCreationTime(fullPath).ToString("yyyy-MM-dd HH:mm:ss"),
            IsVideo = isVid
        };
        OpenPreview(tempItem);
    }

    private static (List<string> existing, List<string> missing) FilterSelectedPaths(object? parameter)
    {
        var existing = new List<string>();
        var missing = new List<string>();

        if (parameter is null) return (existing, missing);

        try
        {
            var items = new List<MediaSearchResultItem>();
            if (parameter is MediaSearchResultItem singleItem)
            {
                items.Add(singleItem);
            }
            else if (parameter is GalleryRow singleRow)
            {
                items.AddRange(singleRow.Items);
            }
            else if (parameter is System.Collections.IEnumerable enumerable)
            {
                foreach (var element in enumerable)
                {
                    if (element is MediaSearchResultItem item)
                    {
                        items.Add(item);
                    }
                    else if (element is GalleryRow row)
                    {
                        items.AddRange(row.Items);
                    }
                }
            }

            foreach (var item in items)
            {
                if (!string.IsNullOrWhiteSpace(item.FullPath))
                {
                    if (File.Exists(item.FullPath))
                    {
                        existing.Add(item.FullPath);
                    }
                    else
                    {
                        missing.Add(item.FullPath);
                    }
                }
            }

            if (missing.Count > 0)
            {
                MessageBox.Show(
                    UiText.MissingFiles(missing.Count, missing),
                    App.GetString("MsgFileNotFound", "文件不存在"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FilterSelectedPaths error: {ex.Message}");
        }

        return (existing, missing);
    }

    [RelayCommand]
    private async Task Open(object? selectedItems)
    {
        var (existing, _) = FilterSelectedPaths(selectedItems);
        if (existing.Count == 0) return;

        if (existing.Count == 1 && ShellServices.IsPicture(existing[0]))
        {
            await ShellServices.OpenImageWithNeighborsAsync(existing[0]);
            return;
        }

        ShellServices.OpenFiles(existing);
    }

    [RelayCommand]
    private void OpenWith(object? selectedItems)
    {
        var (existing, _) = FilterSelectedPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.OpenWith(existing[0], GetMainWindowHandle());
        }
    }

    [RelayCommand]
    private void Copy(object? selectedItems)
    {
        var (existing, _) = FilterSelectedPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.CopyFilesToClipboard(existing);
        }
    }

    [RelayCommand]
    private void CopyPath(object? selectedItems)
    {
        var (existing, missing) = FilterSelectedPaths(selectedItems);
        var allTargeted = existing.Concat(missing).ToList();
        if (allTargeted.Count > 0)
        {
            ShellServices.CopyPathsToClipboard(allTargeted);
        }
    }

    [RelayCommand]
    private void ShowInExplorer(object? selectedItems)
    {
        var (existing, _) = FilterSelectedPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.ShowInExplorer(existing);
        }
    }

    [RelayCommand]
    private void Properties(object? selectedItems)
    {
        var (existing, _) = FilterSelectedPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.ShowProperties(existing, GetMainWindowHandle());
        }
    }

    private IPhoneDeviceRef ResolveIPhoneDeviceRef(string fallbackName) =>
        IPhoneSyncVM?.GetDeviceRef() ?? new IPhoneDeviceRef(null, fallbackName);

    private string ResolveAndroidDeviceId()
    {
        string id = AndroidSyncVM?.AndroidDeviceId ?? "Android Device";
        return string.IsNullOrWhiteSpace(id) ? "Android Device" : id;
    }

    private void PersistManualSelection(ManualSelectionTarget target, bool add, IReadOnlyList<string> keys, string iphoneFallback)
    {
        try
        {
            IPhoneDeviceRef iphoneDevice = target == ManualSelectionTarget.Unified
                ? new IPhoneDeviceRef(null, IPhoneSyncVM?.DeviceModel ?? "iPhone")
                : ResolveIPhoneDeviceRef(iphoneFallback);
            string androidId = ResolveAndroidDeviceId();

            if (add)
            {
                session.AddManualSelections(ArchivePath, target, iphoneDevice, androidId, keys);
            }
            else
            {
                session.RemoveManualSelections(ArchivePath, target, iphoneDevice, androidId, keys);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ManualSelection({target}, add={add}) error: {ex.Message}");
        }
    }

    [RelayCommand]
    private void AddToIPhoneSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.IPhone, add: true, destPaths, "iPhone 15 Pro");
        foreach (var item in items) item.IsManualSelectedForIPhone = true;
        IPhoneSyncVM?.LoadManualSelectionsFromDb();
        IPhoneSyncVM?.RecalculateScopeSummary();
    }

    [RelayCommand]
    private void RemoveFromIPhoneSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.IPhone, add: false, destPaths, "iPhone 15 Pro");
        foreach (var item in items) item.IsManualSelectedForIPhone = false;
        IPhoneSyncVM?.LoadManualSelectionsFromDb();
        IPhoneSyncVM?.RecalculateScopeSummary();
    }

    [RelayCommand]
    private void AddToAndroidSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.Android, add: true, destPaths, "iPhone");
        foreach (var item in items) item.IsManualSelectedForAndroid = true;
        AndroidSyncVM?.LoadManualSelectionsFromDb();
        AndroidSyncVM?.RecalculateScopeSummary();
    }

    [RelayCommand]
    private void RemoveFromAndroidSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.Android, add: false, destPaths, "iPhone");
        foreach (var item in items) item.IsManualSelectedForAndroid = false;
        AndroidSyncVM?.LoadManualSelectionsFromDb();
        AndroidSyncVM?.RecalculateScopeSummary();
    }

    [RelayCommand]
    private void AddToGooglePhotosSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.GooglePhotos, add: true, destPaths, "iPhone");
        foreach (var item in items) item.IsManualSelectedForGooglePhotos = true;
        GooglePhotosVM?.LoadManualSelectionsFromDb();
        GooglePhotosVM?.RecalculateScopeSummary();
    }

    [RelayCommand]
    private void RemoveFromGooglePhotosSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.GooglePhotos, add: false, destPaths, "iPhone");
        foreach (var item in items) item.IsManualSelectedForGooglePhotos = false;
        GooglePhotosVM?.LoadManualSelectionsFromDb();
        GooglePhotosVM?.RecalculateScopeSummary();
    }

    private static List<MediaSearchResultItem> ExtractMediaItems(object? parameter)
    {
        var list = new List<MediaSearchResultItem>();
        if (parameter is MediaSearchResultItem single)
        {
            list.Add(single);
        }
        else if (parameter is System.Collections.IEnumerable collection)
        {
            foreach (var obj in collection)
            {
                if (obj is MediaSearchResultItem item)
                {
                    list.Add(item);
                }
            }
        }
        return list;
    }

    [RelayCommand]
    public void AddToUnifiedSelection(object? parameter)
    {
        var items = ExtractMediaItems(parameter);
        var destPaths = items.Select(x => x.SelectionKey).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (destPaths.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.Unified, add: true, destPaths, "iPhone");
        foreach (var item in items)
        {
            item.IsManualSelected = true;
            item.IsManualSelectedForIPhone = true;
            item.IsManualSelectedForAndroid = true;
            item.IsManualSelectedForGooglePhotos = true;
        }

        IPhoneSyncVM?.LoadManualSelectionsFromDb();
        IPhoneSyncVM?.RecalculateScopeSummary();
        AndroidSyncVM?.LoadManualSelectionsFromDb();
        AndroidSyncVM?.RecalculateScopeSummary();
        GooglePhotosVM?.LoadManualSelectionsFromDb();
        GooglePhotosVM?.RecalculateScopeSummary();
    }

    public void AddItemsToManualSelection(IReadOnlyList<string> relativePaths) =>
        AddItemsToManualSelection("Unified", relativePaths);

    public void AddItemsToManualSelection(string type, IReadOnlyList<string> relativePaths)
    {
        var targets = SearchResults.Where(x => relativePaths.Contains(x.SelectionKey) || relativePaths.Contains(x.RelativePath)).ToList();
        if (targets.Count == 0) return;

        if (string.IsNullOrEmpty(type) || type.Equals("Unified", StringComparison.OrdinalIgnoreCase))
        {
            AddToUnifiedSelection(targets);
        }
        else if (type.Equals("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            AddToIPhoneSelection(targets);
        }
        else if (type.Equals("Android", StringComparison.OrdinalIgnoreCase))
        {
            AddToAndroidSelection(targets);
        }
        else if (type.Equals("Google", StringComparison.OrdinalIgnoreCase))
        {
            AddToGooglePhotosSelection(targets);
        }
    }

    public void RemoveItemsFromManualSelection(IReadOnlyList<string> relativePaths)
    {
        var targets = SearchResults.Where(x => relativePaths.Contains(x.SelectionKey) || relativePaths.Contains(x.RelativePath)).ToList();
        if (targets.Count == 0) return;

        PersistManualSelection(ManualSelectionTarget.Unified, add: false, relativePaths, "iPhone");
        foreach (var item in targets)
        {
            item.IsManualSelected = false;
            item.IsManualSelectedForIPhone = false;
            item.IsManualSelectedForAndroid = false;
            item.IsManualSelectedForGooglePhotos = false;
        }

        IPhoneSyncVM?.LoadManualSelectionsFromDb();
        IPhoneSyncVM?.RecalculateScopeSummary();
        AndroidSyncVM?.LoadManualSelectionsFromDb();
        AndroidSyncVM?.RecalculateScopeSummary();
        GooglePhotosVM?.LoadManualSelectionsFromDb();
        GooglePhotosVM?.RecalculateScopeSummary();
    }

    public void ToggleItemsManualSelection(string type, IReadOnlyList<string> relativePaths)
    {
        var targets = SearchResults.Where(x => relativePaths.Contains(x.SelectionKey) || relativePaths.Contains(x.RelativePath)).ToList();
        if (targets.Count == 0) return;

        bool anyUnselected = targets.Any(x => !x.IsManualSelected);
        if (anyUnselected)
            AddToUnifiedSelection(targets);
        else
            RemoveItemsFromManualSelection(targets.Select(x => x.SelectionKey).ToList());

        NotifyManualSelectionsChanged();
    }

    [RelayCommand]
    public void ToggleUnifiedManualSelection(MediaSearchResultItem item)
    {
        if (item == null) return;
        ToggleItemsManualSelection("Unified", new[] { item.SelectionKey });
    }

    [RelayCommand]
    public void ToggleIPhoneManualSelection(MediaSearchResultItem item) => ToggleUnifiedManualSelection(item);

    [RelayCommand]
    public void ToggleAndroidManualSelection(MediaSearchResultItem item) => ToggleUnifiedManualSelection(item);

    private static IntPtr GetMainWindowHandle()
    {
        var window = Application.Current.MainWindow;
        return window is not null ? new System.Windows.Interop.WindowInteropHelper(window).Handle : IntPtr.Zero;
    }

    /// <summary>
    /// Returns a thumbnail already decoded for the gallery list, when this path is on the current page.
    /// </summary>
    public ImageSource? FindLoadedThumbnail(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return null;
        }

        foreach (MediaSearchResultItem item in SearchResults)
        {
            if (item.ThumbnailImage is not null
                && string.Equals(item.FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return item.ThumbnailImage;
            }
        }

        return null;
    }

    /// <summary>
    /// Decodes one list-row thumbnail: the same still, live-still, and video-frame path the gallery list uses.
    /// </summary>
    public static async Task<ImageSource?> CreateListThumbnailAsync(string fullPath, CancellationToken cancellationToken)
    {
        bool video = WpfThumbnailService.IsVideoPath(fullPath);
        object? result = await WpfThumbnailService.Instance
            .LoadThumbnailAsync(fullPath, video, 200, cancellationToken)
            .ConfigureAwait(false);
        return result as ImageSource;
    }

    private async Task UpgradeVideoPosterAsync(MediaSearchResultItem item, int index)
    {
        try
        {
            object? decoded = await thumbnailService
                .LoadVideoPosterAsync(item.FullPath, 960, CancellationToken.None)
                .ConfigureAwait(false);
            if (decoded is not ImageSource poster)
            {
                return;
            }

            await uiDispatcher.InvokeAsync(() =>
            {
                if (PreviewIndex == index && ReferenceEquals(PreviewItem, item))
                {
                    PreviewImageSource = poster;
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"UpgradeVideoPoster error: {ex.Message}");
        }
    }

    partial void OnIsPreviewPlayingChanged(bool value) => RefreshPlaybackLabel();

    private void RefreshPlaybackLabel()
    {
        PreviewPlaybackLabel = IsPreviewPlaying
            ? App.GetString("PreviewPause", "暂停")
            : App.GetString("PreviewPlay", "播放");
    }

    private async Task LoadCameraModelsAsync()
    {
        string path = ArchivePath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            await uiDispatcher.InvokeAsync(() => RefreshCameraModelItems(session.KnownCameraModels));
            return;
        }

        try
        {
            IReadOnlyList<string> models = await session.LoadCameraModelsAsync(path).ConfigureAwait(false);
            if (!string.Equals(path, ArchivePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await uiDispatcher.InvokeAsync(() =>
            {
                if (string.Equals(path, ArchivePath, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshCameraModelItems(models);
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LoadCameraModels error: {ex.Message}");
        }
    }

    private string ResolveCameraFilter()
    {
        if (CameraInputMode == 0)
        {
            if (string.IsNullOrWhiteSpace(SelectedCameraModel) ||
                string.Equals(SelectedCameraModel, allCamerasLabel, StringComparison.Ordinal))
            {
                return "";
            }

            return SelectedCameraModel.Trim();
        }

        return CameraKeyword.Trim();
    }

    private void RefreshCameraModelItems(IReadOnlyList<string> models)
    {
        allCamerasLabel = App.GetString("CameraAllModels", "全部型号");
        string previous = SelectedCameraModel;
        bool keepSpecific = !string.IsNullOrEmpty(previous)
            && !string.Equals(previous, allCamerasLabel, StringComparison.Ordinal)
            && models.Contains(previous, StringComparer.Ordinal);

        CameraModels.Clear();
        CameraModels.Add(allCamerasLabel);
        foreach (string model in models)
        {
            if (!string.Equals(model, allCamerasLabel, StringComparison.Ordinal))
            {
                CameraModels.Add(model);
            }
        }

        suppressFilterSearch = true;
        SelectedCameraModel = keepSpecific ? previous : allCamerasLabel;
        suppressFilterSearch = false;
    }
}
