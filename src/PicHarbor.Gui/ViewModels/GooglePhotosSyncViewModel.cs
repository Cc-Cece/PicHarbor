using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Search;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public partial class GooglePhotosSyncViewModel : ObservableObject
{
    private readonly GooglePhotosServices services;

    [ObservableProperty]
    private string archivePath = string.Empty;

    [ObservableProperty]
    private GooglePhotosAuthMethod authMethod = GooglePhotosAuthMethod.OAuthCookie;

    public bool IsAuthOAuthCookie
    {
        get => AuthMethod == GooglePhotosAuthMethod.OAuthCookie;
        set
        {
            if (value && AuthMethod != GooglePhotosAuthMethod.OAuthCookie)
            {
                AuthMethod = GooglePhotosAuthMethod.OAuthCookie;
                NotifyAuthMethodProperties();
                UpdateConnectionStatusDisplay();
                SaveConfig();
            }
        }
    }

    public bool IsAuthAndroidData
    {
        get => AuthMethod == GooglePhotosAuthMethod.AndroidAuthData;
        set
        {
            if (value && AuthMethod != GooglePhotosAuthMethod.AndroidAuthData)
            {
                AuthMethod = GooglePhotosAuthMethod.AndroidAuthData;
                NotifyAuthMethodProperties();
                UpdateConnectionStatusDisplay();
                SaveConfig();
            }
        }
    }

    private void NotifyAuthMethodProperties()
    {
        OnPropertyChanged(nameof(IsAuthOAuthCookie));
        OnPropertyChanged(nameof(IsAuthAndroidData));
    }

    [ObservableProperty]
    private string oAuthCookie = string.Empty;

    [ObservableProperty]
    private string authData = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProxyDisplayText))]
    private string proxy = string.Empty;

    public string ProxyDisplayText => !string.IsNullOrWhiteSpace(Proxy)
        ? $"{Proxy} {services.Localizer.GetString("ProxyConfiguredSuffix", "(已配置)")}"
        : services.Localizer.GetString("ProxyDirect", "直连 (未配置代理)");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTestingProxy))]
    private bool isTestingProxy;

    public bool IsNotTestingProxy => !IsTestingProxy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProxyStatusText))]
    private string proxyStatusText = string.Empty;

    public bool HasProxyStatusText => !string.IsNullOrWhiteSpace(ProxyStatusText);

    [ObservableProperty]
    private string proxyStatusColor = "#93C5FD";

    [ObservableProperty]
    private string accountEmail = "未登录 / 未设置凭据";

    [ObservableProperty]
    private string connectionStatusText = "未配置凭据";

    [ObservableProperty]
    private bool isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTestingConnection))]
    private bool isTestingConnection;

    public bool IsNotTestingConnection => !IsTestingConnection;

    [ObservableProperty]
    private string testStatusText = string.Empty;

    // --- Scope Properties ---
    [ObservableProperty]
    private GooglePhotosScopeMode scopeMode = GooglePhotosScopeMode.All;

    public bool IsScopeAll
    {
        get => ScopeMode == GooglePhotosScopeMode.All;
        set
        {
            if (value && ScopeMode != GooglePhotosScopeMode.All)
            {
                ScopeMode = GooglePhotosScopeMode.All;
                NotifyScopeProperties();
                RecalculateScopeSummary();
            }
        }
    }

    public bool IsScopeManualSelection
    {
        get => ScopeMode == GooglePhotosScopeMode.ManualSelection;
        set
        {
            if (value && ScopeMode != GooglePhotosScopeMode.ManualSelection)
            {
                ScopeMode = GooglePhotosScopeMode.ManualSelection;
                NotifyScopeProperties();
                RecalculateScopeSummary();
            }
        }
    }

    public bool IsScopeCustomTarget
    {
        get => ScopeMode == GooglePhotosScopeMode.CustomTarget;
        set
        {
            if (value && ScopeMode != GooglePhotosScopeMode.CustomTarget)
            {
                ScopeMode = GooglePhotosScopeMode.CustomTarget;
                NotifyScopeProperties();
                RecalculateScopeSummary();
            }
        }
    }

    private void NotifyScopeProperties()
    {
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeManualSelection));
        OnPropertyChanged(nameof(IsScopeCustomTarget));
    }

    [ObservableProperty]
    private DateTime? scopeDateFrom;

    [ObservableProperty]
    private DateTime? scopeDateTo;

    [ObservableProperty]
    private string scopeDateFromText = string.Empty;

    [ObservableProperty]
    private string scopeDateToText = string.Empty;

    partial void OnScopeDateFromChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? string.Empty;
        if (scopeDateFromText != formatted)
        {
            scopeDateFromText = formatted;
        }

        RecalculateScopeSummary();
    }

    partial void OnScopeDateToChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? string.Empty;
        if (scopeDateToText != formatted)
        {
            scopeDateToText = formatted;
        }

        RecalculateScopeSummary();
    }

    partial void OnScopeDateFromTextChanged(string value)
    {
        if (DateTime.TryParse(value, out DateTime dt))
        {
            if (scopeDateFrom != dt.Date)
            {
                scopeDateFrom = dt.Date;
            }
        }
        else if (string.IsNullOrWhiteSpace(value) && scopeDateFrom is not null)
        {
            scopeDateFrom = null;
        }

        RecalculateScopeSummary();
    }

    partial void OnScopeDateToTextChanged(string value)
    {
        if (DateTime.TryParse(value, out DateTime dt))
        {
            if (scopeDateTo != dt.Date)
            {
                scopeDateTo = dt.Date;
            }
        }
        else if (string.IsNullOrWhiteSpace(value) && scopeDateTo is not null)
        {
            scopeDateTo = null;
        }

        RecalculateScopeSummary();
    }

    [RelayCommand]
    private void SetDatePresetLast30Days() => ApplyDatePreset(AndroidDatePreset.Last30Days);

    [RelayCommand]
    private void SetDatePresetLast90Days() => ApplyDatePreset(AndroidDatePreset.Last90Days);

    [RelayCommand]
    private void SetDatePresetLast1Year() => ApplyDatePreset(AndroidDatePreset.Last1Year);

    [RelayCommand]
    private void SetDatePresetThisYear() => ApplyDatePreset(AndroidDatePreset.ThisYear);

    private void ApplyDatePreset(AndroidDatePreset preset)
    {
        var (from, to) = AndroidBackupScopePlanner.ComputeDatePreset(preset, services.TimeProvider);
        ScopeDateTo = to;
        ScopeDateFrom = from;
    }

    [RelayCommand]
    private void ClearDateRange()
    {
        ScopeDateFrom = null;
        ScopeDateTo = null;
        ScopeDateFromText = string.Empty;
        ScopeDateToText = string.Empty;
    }

    [ObservableProperty]
    private string customTargetPath = string.Empty;

    partial void OnCustomTargetPathChanged(string value) => RecalculateScopeSummary();

    [ObservableProperty]
    private string scopeSummaryText = "📊 当前筛选结果: 预计上传 0 项，约 0 B";

    [ObservableProperty]
    private int manualSelectionCount;

    [ObservableProperty]
    private string manualSelectionCountText = "已选择 0 项媒体";

    [ObservableProperty]
    private string manualSelectionModalBtnText = "👁️ 查看/编辑上传清单 (0)";

    public bool HasManualSelections => ManualSelectionCount > 0;
    public bool HasNoManualSelections => ManualSelectionCount == 0;

    [ObservableProperty]
    private bool isManualModalOpen;

    /// <summary>Multi-level subfolder tree for the unified scope filter (checked set = active subfolder filter).</summary>
    public ObservableCollection<SubfolderNodeViewModel> FolderTree { get; } = new();

    /// <summary>Indicates whether any node in the folder tree is checked (= subfolder filter enabled).</summary>
    public bool HasSubfolderFilter => FolderTree.Any(HasCheckedDescendant);

    private ScopeSelectionPersistence? selectionPersist;

    /// <summary>Debounced journal persistence of the subfolder tree selection (kind: google_upload).</summary>
    private ScopeSelectionPersistence SelectionPersist => selectionPersist ??= new ScopeSelectionPersistence(
        () => ArchivePath,
        () => "google_upload",
        () => "default",
        () => FolderTree);

    private static bool HasCheckedDescendant(SubfolderNodeViewModel node) =>
        node.IsChecked == true || node.Children.Any(HasCheckedDescendant);

    /// <summary>Inline policy for entries without capture date while the date filter is active (default: include).</summary>
    [ObservableProperty]
    private bool includeUndatedFiles = true;

    partial void OnIncludeUndatedFilesChanged(bool value) => RecalculateScopeSummary();

    /// <summary>Count of entries passing other conditions but lacking any capture date (only tracked while the date filter is active).</summary>
    [ObservableProperty]
    private int undatedCandidateCount;

    partial void OnUndatedCandidateCountChanged(int value)
    {
        OnPropertyChanged(nameof(IsUndatedHintVisible));
        OnPropertyChanged(nameof(UndatedHintText));
    }

    public bool IsUndatedHintVisible => UndatedCandidateCount > 0;
    public string UndatedHintText => services.Localizer.Format("ScopeUndatedHint", "发现 {0} 项无日期文件", UndatedCandidateCount);

    private ScopeFilterSet BuildScopeFilters(DateTime? dateFrom, DateTime? dateTo) => new()
    {
        SelectedSubfolders = SubfolderTreeBuilder.CollectSelected(FolderTree),
        DateFrom = dateFrom,
        DateTo = dateTo,
        UndatedPolicy = IncludeUndatedFiles ? UndatedFilePolicy.Include : UndatedFilePolicy.Skip,
    };

    public ObservableCollection<ManualSelectedItemViewModel> ManualSelectedItems { get; } = new();

    // --- Album Mode Properties ---
    [ObservableProperty]
    private GooglePhotosAlbumMode albumMode = GooglePhotosAlbumMode.None;

    public bool IsAlbumNone
    {
        get => AlbumMode == GooglePhotosAlbumMode.None;
        set
        {
            if (value && AlbumMode != GooglePhotosAlbumMode.None)
            {
                AlbumMode = GooglePhotosAlbumMode.None;
                NotifyAlbumProperties();
                SaveConfig();
            }
        }
    }

    public bool IsAlbumAuto
    {
        get => AlbumMode == GooglePhotosAlbumMode.AutoParentDir;
        set
        {
            if (value && AlbumMode != GooglePhotosAlbumMode.AutoParentDir)
            {
                AlbumMode = GooglePhotosAlbumMode.AutoParentDir;
                NotifyAlbumProperties();
                SaveConfig();
            }
        }
    }

    public bool IsAlbumCustom
    {
        get => AlbumMode == GooglePhotosAlbumMode.CustomName;
        set
        {
            if (value && AlbumMode != GooglePhotosAlbumMode.CustomName)
            {
                AlbumMode = GooglePhotosAlbumMode.CustomName;
                NotifyAlbumProperties();
                SaveConfig();
            }
        }
    }

    public bool IsAlbumId
    {
        get => AlbumMode == GooglePhotosAlbumMode.AlbumId;
        set
        {
            if (value && AlbumMode != GooglePhotosAlbumMode.AlbumId)
            {
                AlbumMode = GooglePhotosAlbumMode.AlbumId;
                NotifyAlbumProperties();
                SaveConfig();
            }
        }
    }

    private void NotifyAlbumProperties()
    {
        OnPropertyChanged(nameof(IsAlbumNone));
        OnPropertyChanged(nameof(IsAlbumAuto));
        OnPropertyChanged(nameof(IsAlbumCustom));
        OnPropertyChanged(nameof(IsAlbumId));
    }

    [ObservableProperty]
    private string customAlbumName = string.Empty;

    [ObservableProperty]
    private string albumId = string.Empty;

    // --- Advanced Options ---
    [ObservableProperty]
    private int threads = 3;

    [ObservableProperty]
    private bool unlimitedQuality = true;

    [ObservableProperty]
    private bool storageSaver;

    [ObservableProperty]
    private GooglePhotosLiveStrategy liveStrategy = GooglePhotosLiveStrategy.ApplePair;

    [ObservableProperty]
    private bool skipExistingFilenames = true;

    [ObservableProperty]
    private string gpmcPath = @"C:\Users\Kanbara\Code\01_projects\01_PicHarbor\gpmc";

    [ObservableProperty]
    private int timeoutSeconds = 60;

    [ObservableProperty]
    private int autoRetryAttempts = 3;

    [ObservableProperty]
    private double retryDelaySeconds = 2.0;

    [ObservableProperty]
    private bool isAdvancedExpanded;

    // --- Live Transfer State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSyncing))]
    [NotifyPropertyChangedFor(nameof(CanRetryFailed))]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(IsFreshIdle))]
    private bool isSyncing;

    public bool IsNotSyncing => !IsSyncing;
    public bool IsFinalizing => IsSyncing && (phaseToken is "archiving" or "preparing_records" or "saving_records" or "finishing");

    [ObservableProperty]
    private bool isProgressIndeterminate;

    partial void OnIsSyncingChanged(bool value) => IsProgressIndeterminate = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(IsFreshIdle))]
    [NotifyPropertyChangedFor(nameof(ShowPauseBanner))]
    private bool isPaused;

    public bool IsPausing => IsSyncing && services.SessionService.IsPauseRequested;
    public bool CanPause => IsSyncing && !services.SessionService.PreparationInProgress && !IsFinalizing && !services.SessionService.IsPauseRequested;
    public bool CanResume => IsPaused && !IsSyncing;
    public bool IsFreshIdle => !IsSyncing && !IsPaused;
    public bool ShowPauseBanner => IsPaused;

    [ObservableProperty]
    private string pausedBannerTitle = string.Empty;

    [ObservableProperty]
    private string pausedBannerSubtitle = string.Empty;

    private void UpdatePausedBanner()
    {
        PausedBannerTitle = services.Localizer.GetString("GooglePhotosPausedBannerTitle", "⏸️ 当前方案已暂停");
        int totalProcessed = UploadedCount + SkippedCount;
        int totalFiles = services.SessionService.ActivePlanTotalFiles > 0
            ? services.SessionService.ActivePlanTotalFiles
            : (totalProcessed + FailedCount);
        PausedBannerSubtitle = services.Localizer.Format(
            "GooglePhotosPausedBannerSubtitle",
            "已完成 {0}/{1} 项 (失败 {2} 项)。您可以点击【继续上传】恢复剩余进度，或点击【重试失败文件】重新上传失败项。",
            totalProcessed,
            totalFiles,
            FailedCount);
    }

    private void ResetTransferUi()
    {
        IsPaused = false;
        uploadedDetails.Clear();
        skippedDetails.Clear();
        failedDetails.Clear();
        DetailItems.Clear();
        UploadedCount = 0;
        SkippedCount = 0;
        FailedCount = 0;
        ProgressValue = 0;
        TransferredSizeText = "0 B / 0 B";
        SpeedBytesPerSecond = 0;
        SpeedText = "--";
        EtaText = "--";
        CurrentFile = "--";
        CurrentPhase = "--";
        CurrentFilePercent = 0;
    }

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private string progressText = "准备就绪";

    [ObservableProperty]
    private int uploadedCount;

    [ObservableProperty]
    private int skippedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetryFailed))]
    [NotifyPropertyChangedFor(nameof(RetryFailedLabel))]
    private int failedCount;

    public bool CanRetryFailed => FailedCount > 0 && IsNotSyncing;
    public string RetryFailedLabel => services.Localizer.Format("FmtGoogleRetryFailedButton", "重试失败项（{0:N0}）", FailedCount);
    public bool IsFailedDetailOpen => IsDetailModalOpen && currentDetailView == GooglePhotosDetailViewType.Failed;

    [ObservableProperty]
    private bool isDetailModalOpen;

    [ObservableProperty]
    private string detailModalTitle = string.Empty;

    [ObservableProperty]
    private ObservableCollection<TransferItemDetail> detailItems = new();

    private readonly List<TransferItemDetail> uploadedDetails = [];
    private readonly List<TransferItemDetail> skippedDetails = [];
    private readonly List<TransferItemDetail> failedDetails = [];

    private enum GooglePhotosDetailViewType { None, Uploaded, Skipped, Failed }
    private GooglePhotosDetailViewType currentDetailView = GooglePhotosDetailViewType.None;

    [RelayCommand]
    private void ShowUploadedDetails()
    {
        currentDetailView = GooglePhotosDetailViewType.Uploaded;
        DetailModalTitle = services.Localizer.GetString("GooglePhotosModalTitleUploaded", "☁️ Google 相册 已上传文件明细 (Uploaded)");
        DetailItems = new ObservableCollection<TransferItemDetail>(uploadedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowSkippedDetails()
    {
        currentDetailView = GooglePhotosDetailViewType.Skipped;
        DetailModalTitle = services.Localizer.GetString("GooglePhotosModalTitleSkipped", "☁️ Google 相册 已跳过文件明细 (Skipped - 云端已存在)");
        DetailItems = new ObservableCollection<TransferItemDetail>(skippedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowFailedDetails()
    {
        currentDetailView = GooglePhotosDetailViewType.Failed;
        DetailModalTitle = services.Localizer.GetString("GooglePhotosModalTitleFailed", "⚠️ Google 相册 失败文件明细 (Failed)");
        DetailItems = new ObservableCollection<TransferItemDetail>(failedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void CloseDetailModal()
    {
        currentDetailView = GooglePhotosDetailViewType.None;
        IsDetailModalOpen = false;
    }

    [ObservableProperty]
    private string transferredSizeText = "0 B / 0 B";

    [ObservableProperty]
    private string speedText = "--";

    public double SpeedBytesPerSecond { get; private set; }

    [ObservableProperty]
    private int remainingFilesCount;

    [ObservableProperty]
    private string etaText = "--";

    [ObservableProperty]
    private string currentFile = "--";

    [ObservableProperty]
    private string currentPhase = "--";

    [ObservableProperty]
    private double currentFilePercent;

    public ObservableCollection<string> LogEntries { get; } = new()
    {
        "[INFO] Google 相册 (gpmc) 增量上传模块已准备就绪。",
        "[INFO] 请在“配置凭据”中填入 auth_data 并验证连接，即可将媒体增量同步至 Google 相册。",
    };

    public Action? NavigateToSearchAction { get; set; }
    public Action? NavigateToSettingsAction { get; set; }

    public GooglePhotosSyncViewModel() : this(GooglePhotosServices.CreateWpfDefault()) { }

    public GooglePhotosSyncViewModel(GooglePhotosServices services)
    {
        this.services = services;
        LoadConfig();
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(ProxyDisplayText));
        RefreshAccountLabel();
        UpdateConnectionStatusDisplay();
        RefreshManualTexts();
        OnPropertyChanged(nameof(UndatedHintText));
        RecalculateScopeSummary();
        if (IsPaused)
        {
            UpdatePausedBanner();
        }

        OnPropertyChanged(nameof(RetryFailedLabel));
        RefreshPhaseLabel();
        if (progressSticky.HasValue)
        {
            ProgressText = progressSticky.Current;
        }
        else if (!IsSyncing)
        {
            ProgressText = services.Localizer.GetString("MsgReady", "准备就绪");
        }

        if (testSticky.HasValue)
        {
            TestStatusText = testSticky.Current;
        }
    }

    private bool suppressAccountSave;
    private string? accountLabelKey;
    private string accountLabelFallback = string.Empty;
    private string phaseToken = string.Empty;
    private readonly StickyText progressSticky = new();
    private readonly StickyText testSticky = new();

    private void SetAccountLabel(string key, string fallback)
    {
        accountLabelKey = key;
        accountLabelFallback = fallback;
        suppressAccountSave = true;
        AccountEmail = services.Localizer.GetString(key, fallback);
        suppressAccountSave = false;
    }

    private void RefreshAccountLabel()
    {
        if (accountLabelKey is not null)
        {
            SetAccountLabel(accountLabelKey, accountLabelFallback);
        }
    }

    private void RefreshManualTexts()
    {
        ManualSelectionCountText = services.Localizer.Format("ScopeManualCountText", "已选择 {0} 项媒体", ManualSelectionCount);
        ManualSelectionModalBtnText = services.Localizer.Format("GooglePhotosViewEditListBtn", "👁️ 查看/编辑上传清单 ({0})", ManualSelectionCount);
    }

    private void SetPhase(string token, string key, string fallback)
    {
        phaseToken = token;
        CurrentPhase = services.Localizer.GetString(key, fallback);
    }

    private void RefreshPhaseLabel()
    {
        switch (phaseToken)
        {
            case "starting": SetPhase("starting", "GoogleStarting", "启动中..."); break;
            case "resuming": SetPhase("resuming", "GooglePhotosResumingPhase", "继续上传中..."); break;
            case "retry": SetPhase("retry", "GoogleRetryPrep", "准备重试..."); break;
            case "paused": SetPhase("paused", "GooglePhotosPausedPhase", "已暂停"); break;
            case "pausing": SetPhase("pausing", "GooglePhotosPausingPhase", "正在暂停..."); break;
            case "stopped": SetPhase("stopped", "GoogleStopped", "已停止"); break;
            case "failed": SetPhase("failed", "GooglePhaseFailed", "失败"); break;
            case "ended": SetPhase("ended", "GooglePhaseEnded", "已结束"); break;
            case "archiving": SetPhase("archiving", "GoogleArchivingAlbums", "正在归档相册"); break;
            case "saving_records": SetPhase("saving_records", "GoogleSavingRecords", "正在保存同步记录"); break;
            case "preparing_records": SetPhase("preparing_records", "GooglePreparingRecords", "正在整理数据库索引"); break;
            case "finishing": SetPhase("finishing", "GoogleFinishing", "正在收尾"); break;
        }
    }

    private bool EnsureCredential()
    {
        if (GooglePhotosScopeService.HasEffectiveCredential(AuthMethod, OAuthCookie, AuthData))
        {
            return true;
        }

        string msg = AuthMethod == GooglePhotosAuthMethod.OAuthCookie
            ? services.Localizer.GetString("GoogleNeedCookieBody", "请先配置 Google oauth_token Cookie 凭据后方可上传。")
            : services.Localizer.GetString("GoogleNeedAuthBody", "请先配置 Google auth_data 凭据后方可上传。");
        services.DialogService.ShowWarning(msg, services.Localizer.GetString("GoogleCredentialTitle", "凭据未设置"));
        return false;
    }

    private void LoadConfig()
    {
        GooglePhotosConfigSnapshot config = services.ConfigStore.Load();
        AuthMethod = config.AuthMethod;
        OAuthCookie = config.OAuthCookie;
        AuthData = config.AuthData;
        Proxy = config.Proxy;
        if (!string.IsNullOrWhiteSpace(config.AccountEmail))
        {
            AccountEmail = config.AccountEmail;
        }

        AlbumMode = config.AlbumMode;
        CustomAlbumName = config.CustomAlbumName;
        AlbumId = config.AlbumId;
        Threads = config.Threads;
        UnlimitedQuality = config.UnlimitedQuality;
        StorageSaver = config.StorageSaver;
        LiveStrategy = config.LiveStrategy;
        SkipExistingFilenames = config.SkipExistingFilenames;
        GpmcPath = config.GpmcPath;
        TimeoutSeconds = config.TimeoutSeconds;
        AutoRetryAttempts = config.AutoRetryAttempts;
        RetryDelaySeconds = config.RetryDelaySeconds;

        NotifyAuthMethodProperties();
        NotifyAlbumProperties();
        if (string.IsNullOrWhiteSpace(config.AccountEmail))
        {
            ApplyExtractedCredentialState();
        }
        else
        {
            IsConnected = !string.IsNullOrWhiteSpace(OAuthCookie) || !string.IsNullOrWhiteSpace(AuthData);
            UpdateConnectionStatusDisplay();
        }
    }

    public void SaveConfig()
    {
        services.ConfigStore.Save(new GooglePhotosConfigSnapshot
        {
            AuthMethod = AuthMethod,
            OAuthCookie = OAuthCookie,
            AccountEmail = AccountEmail,
            AuthData = AuthData,
            Proxy = Proxy,
            AlbumMode = AlbumMode,
            CustomAlbumName = CustomAlbumName,
            AlbumId = AlbumId,
            Threads = Threads,
            UnlimitedQuality = UnlimitedQuality,
            StorageSaver = StorageSaver,
            LiveStrategy = LiveStrategy,
            SkipExistingFilenames = SkipExistingFilenames,
            GpmcPath = GpmcPath,
            TimeoutSeconds = TimeoutSeconds,
            AutoRetryAttempts = AutoRetryAttempts,
            RetryDelaySeconds = RetryDelaySeconds,
        });
    }

    partial void OnOAuthCookieChanged(string? oldValue, string newValue)
    {
        if (!string.IsNullOrWhiteSpace(oldValue) && !string.Equals(oldValue, newValue, StringComparison.Ordinal))
        {
            AuthData = string.Empty;
            IsConnected = false;
        }

        SaveConfig();
        UpdateConnectionStatusDisplay();
    }

    partial void OnAuthDataChanged(string value)
    {
        SaveConfig();
        ApplyExtractedCredentialState();
    }

    partial void OnAccountEmailChanged(string value)
    {
        if (!suppressAccountSave)
        {
            SaveConfig();
        }
    }

    partial void OnProxyChanged(string value) => SaveConfig();
    partial void OnCustomAlbumNameChanged(string value) => SaveConfig();
    partial void OnAlbumIdChanged(string value) => SaveConfig();
    partial void OnThreadsChanged(int value) => SaveConfig();
    partial void OnUnlimitedQualityChanged(bool value) => SaveConfig();
    partial void OnStorageSaverChanged(bool value) => SaveConfig();
    partial void OnLiveStrategyChanged(GooglePhotosLiveStrategy value) => SaveConfig();
    partial void OnSkipExistingFilenamesChanged(bool value) => SaveConfig();
    partial void OnGpmcPathChanged(string value) => SaveConfig();
    partial void OnTimeoutSecondsChanged(int value) => SaveConfig();
    partial void OnAutoRetryAttemptsChanged(int value) => SaveConfig();
    partial void OnRetryDelaySecondsChanged(double value) => SaveConfig();

    partial void OnArchivePathChanged(string value)
    {
        LoadFolderTree();
        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
    }

    private void ApplyExtractedCredentialState()
    {
        GooglePhotosCredentialState state = GooglePhotosScopeService.ExtractCredentialState(AuthData, OAuthCookie);
        if (state.Email is not null)
        {
            accountLabelKey = null;
            AccountEmail = state.Email;
            IsConnected = true;
        }
        else if (state.AccountLabelKey is not null)
        {
            SetAccountLabel(state.AccountLabelKey, state.AccountLabelFallback);
            IsConnected = state.IsConnected;
        }

        UpdateConnectionStatusDisplay();
    }

    private void UpdateConnectionStatusDisplay()
    {
        GooglePhotosConnectionStatus status = GooglePhotosScopeService.ResolveConnectionStatus(
            AuthMethod, IsConnected, AccountEmail, OAuthCookie, AuthData);
        ConnectionStatusText = services.Localizer.Format(status.ResourceKey, status.Fallback, status.Args);
    }

    [RelayCommand]
    private async Task LoginViaWebViewAsync()
    {
        try
        {
            string? token = services.DialogService.CaptureOAuthCookieViaWebView(Proxy);
            if (!string.IsNullOrWhiteSpace(token))
            {
                OAuthCookie = token;
                SaveConfig();
                LogEntries.Add("[INFO] 已通过内置浏览器成功捕获 OAuth Token Cookie，正在自动测试连接...");
                await TestConnectionAsync();
            }
        }
        catch (Exception ex)
        {
            LogEntries.Add($"[ERROR] 打开登录窗口失败: {ex.Message}");
            services.DialogService.ShowWarning(
                services.Localizer.Format("FmtGoogleOpenLoginFailed", "打开登录窗口失败:\n{0}", ex.Message),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
        }
    }

    [RelayCommand]
    private void OpenEmbeddedSetupUrl()
    {
        const string setupUrl = "https://accounts.google.com/EmbeddedSetup";
        try
        {
            services.DialogService.OpenExternalUrl(setupUrl);
            LogEntries.Add($"[INFO] 已在默认浏览器打开 Google Embedded Setup ({setupUrl})。");
        }
        catch (Exception ex)
        {
            LogEntries.Add($"[ERROR] 打开浏览器失败: {ex.Message}");
            services.DialogService.ShowInfo(
                services.Localizer.GetString("GoogleBrowserManual", "无法自动打开浏览器，请手动访问:\nhttps://accounts.google.com/EmbeddedSetup"),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
        }
    }

    [RelayCommand]
    private async Task TestProxyAsync()
    {
        if (IsTestingProxy)
        {
            return;
        }

        IsTestingProxy = true;
        ProxyStatusColor = "#93C5FD";
        ProxyStatusText = services.Localizer.GetString("GooglePhotosTestingProxy", "⏳ 正在测试网络代理连通性并探测 Google 服务器...");
        LogEntries.Add($"[INFO] 正在测试代理连通性: {(string.IsNullOrWhiteSpace(Proxy) ? "直连" : Proxy)}");

        try
        {
            GooglePhotosProxyTestOutcome outcome = await services.SessionService.TestProxyAsync(Proxy);
            if (outcome.Success)
            {
                ProxyStatusColor = "#10B981";
                ProxyStatusText = $"✅ {outcome.Message}";
                LogEntries.Add($"[INFO] {outcome.Message}");
                if (outcome.NormalizedProxyToAdopt is not null)
                {
                    Proxy = outcome.NormalizedProxyToAdopt;
                    SaveConfig();
                }
            }
            else
            {
                ProxyStatusColor = "#EF4444";
                ProxyStatusText = $"❌ {outcome.Message}";
                LogEntries.Add($"[ERROR] {outcome.Message}");
            }
        }
        catch (Exception ex)
        {
            ProxyStatusColor = "#EF4444";
            ProxyStatusText = services.Localizer.Format("FmtGoogleProxyError", "❌ 代理测试异常: {0}", ex.Message);
            LogEntries.Add($"[ERROR] 代理测试异常: {ex.Message}");
        }
        finally
        {
            IsTestingProxy = false;
        }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        string credential = AuthMethod == GooglePhotosAuthMethod.OAuthCookie
            ? (!string.IsNullOrWhiteSpace(OAuthCookie) ? OAuthCookie : AuthData)
            : AuthData;
        if (string.IsNullOrWhiteSpace(credential))
        {
            TestStatusText = testSticky.Set(
                AuthMethod == GooglePhotosAuthMethod.OAuthCookie ? "GoogleNeedCookie" : "GoogleNeedAuthData",
                AuthMethod == GooglePhotosAuthMethod.OAuthCookie
                    ? "❌ 请先填入从浏览器获取的 oauth_token Cookie。"
                    : "❌ 请先在凭据输入框填入 auth_data。");
            return;
        }

        IsTestingConnection = true;
        TestStatusText = testSticky.Set("GoogleTestingCreds", "⏳ 正在连接 Google API 验证凭据与网络...");

        var config = new GooglePhotosSyncConfig
        {
            AuthMethod = AuthMethod,
            OAuthTokenCookie = OAuthCookie,
            AuthData = AuthData,
            Proxy = Proxy,
            TimeoutSeconds = TimeoutSeconds,
            GpmcPath = GpmcPath,
            LiveStrategy = LiveStrategy,
        };

        try
        {
            GooglePhotosAuthTestOutcome result = await services.SessionService.TestAuthAsync(config);
            if (result.Success)
            {
                IsConnected = true;
                if (!string.IsNullOrWhiteSpace(result.Email))
                {
                    accountLabelKey = null;
                    AccountEmail = result.Email;
                }

                if (!string.IsNullOrWhiteSpace(result.ExchangedAuthData))
                {
                    AuthData = result.ExchangedAuthData;
                }

                SaveConfig();
                TestStatusText = testSticky.Set("FmtGoogleVerifyOk", "✅ 验证成功! 账号: {0}", AccountEmail);
                UpdateConnectionStatusDisplay();
                LogEntries.Add($"[INFO] 凭据测试成功，Google 账号: {AccountEmail}");
            }
            else
            {
                TestStatusText = testSticky.Set("FmtGoogleVerifyFail", "❌ 验证失败: {0}", result.ErrorMessage ?? string.Empty);
                LogEntries.Add($"[ERROR] 凭据测试失败: {result.ErrorMessage}");
            }
        }
        catch (Exception ex)
        {
            TestStatusText = testSticky.Set("FmtGoogleVerifyError", "❌ 验证出错: {0}", ex.Message);
            LogEntries.Add($"[ERROR] 验证出错: {ex.Message}");
        }
        finally
        {
            IsTestingConnection = false;
        }
    }

    [RelayCommand]
    private void Logout()
    {
        OAuthCookie = string.Empty;
        AuthData = string.Empty;
        SetAccountLabel("GoogleSignedOut", "未登录 / 未设置凭据");
        IsConnected = false;
        ConnectionStatusText = services.Localizer.GetString("GoogleAccountNoCredential", "未配置凭据");
        testSticky.Clear();
        TestStatusText = string.Empty;

        services.ConfigStore.ClearCredentials();
        LogEntries.Add("[INFO] 已成功注销 Google 账号凭据。");
    }

    [RelayCommand]
    private void NavigateToSettings() => NavigateToSettingsAction?.Invoke();

    [RelayCommand]
    private void BrowseCustomTarget()
    {
        string? folder = services.DialogService.PickFolder(
            services.Localizer.GetString("GooglePickUploadFolder", "选择要上传的文件夹"));
        if (folder is not null)
        {
            CustomTargetPath = folder;
        }
    }

    [RelayCommand]
    private void BrowseGpmcPath()
    {
        string? folder = services.DialogService.PickFolder(
            services.Localizer.GetString("GooglePickGpmc", "选择 gpmc 仓库根目录"));
        if (folder is not null)
        {
            GpmcPath = folder;
        }
    }

    public void LoadFolderTree()
    {
        SelectionPersist.Flush();
        SelectionPersist.Invalidate();
        FolderTree.Clear();
        if (string.IsNullOrWhiteSpace(ArchivePath) || !Directory.Exists(ArchivePath))
        {
            return;
        }

        try
        {
            using var journal = TransferJournal.OpenReadOnly(ArchivePath);
            IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(ArchivePath);
            ObservableCollection<SubfolderNodeViewModel> tree = SubfolderTreeBuilder.Build(manifest.Select(m => m.DestPath));
            SelectionPersist.RestoreInto(ArchivePath, tree);
            foreach (SubfolderNodeViewModel root in tree)
            {
                root.OnCheckedChanged = () =>
                {
                    OnPropertyChanged(nameof(HasSubfolderFilter));
                    RecalculateScopeSummary();
                    SelectionPersist.ScheduleSave();
                };
                FolderTree.Add(root);
            }

            OnPropertyChanged(nameof(HasSubfolderFilter));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load folder tree: {ex.Message}");
            SelectionPersist.Invalidate();
        }
    }

    public void LoadManualSelectionsFromDb()
    {
        ManualSelectedItems.Clear();
        try
        {
            foreach (GooglePhotosManualItem item in services.ScopeService.LoadManualSelections(ArchivePath))
            {
                ManualSelectedItems.Add(new ManualSelectedItemViewModel
                {
                    RelativePath = item.RelativePath,
                    FullPath = item.FullPath,
                    CapturedAt = item.CapturedAt,
                    SizeBytes = item.SizeBytes,
                    SizeText = item.SizeText,
                });
            }

            ManualSelectionCount = ManualSelectedItems.Count;
            RefreshManualTexts();
            OnPropertyChanged(nameof(HasManualSelections));
            OnPropertyChanged(nameof(HasNoManualSelections));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load manual selections: {ex.Message}");
        }
    }

    public void SyncWithUnifiedManualSelections(IEnumerable<ManualSelectedItemViewModel> items)
    {
        ManualSelectedItems.Clear();
        foreach (ManualSelectedItemViewModel item in items)
        {
            ManualSelectedItems.Add(item);
        }

        ManualSelectionCount = ManualSelectedItems.Count;
        RefreshManualTexts();
        OnPropertyChanged(nameof(HasManualSelections));
        OnPropertyChanged(nameof(HasNoManualSelections));
        RecalculateScopeSummary();
    }

    public HashSet<string> GetManualSelectionPathsSet()
    {
        try
        {
            return services.ScopeService.GetManualSelectionPaths(ArchivePath);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public void RecalculateScopeSummary()
    {
        try
        {
            DateTime? dateFrom = DateTime.TryParse(ScopeDateFromText, out DateTime df) ? df : null;
            DateTime? dateTo = DateTime.TryParse(ScopeDateToText, out DateTime dt) ? dt : null;
            GooglePhotosScopeEstimate estimate = services.ScopeService.EstimateScope(
                ArchivePath,
                ScopeMode,
                CustomTargetPath,
                BuildScopeFilters(dateFrom, dateTo));

            UndatedCandidateCount = estimate.UndatedCandidateCount;
            ScopeSummaryText = services.Localizer.Format(estimate.SummaryKey, estimate.SummaryFallback, estimate.SummaryArgs);
        }
        catch (Exception ex)
        {
            ScopeSummaryText = services.Localizer.Format("FmtGoogleScopeError", "📊 统计出错: {0}", ex.Message);
        }
    }

    [RelayCommand]
    private void ClearManualSelections()
    {
        try
        {
            services.ScopeService.ClearManualSelections(ArchivePath);
            LoadManualSelectionsFromDb();
            RecalculateScopeSummary();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to clear manual selections: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ClearAllManualSelections() => ClearManualSelections();

    [RelayCommand]
    private void PickFilesFromExplorer()
    {
        string[]? files = services.DialogService.PickMediaFiles(
            services.Localizer.GetString("TitlePickFilesFromExplorer", "从资源管理器挑选照片..."),
            services.Localizer.GetString("FilterMediaFiles", "媒体文件|*.jpg;*.jpeg;*.heic;*.png;*.webp;*.mov;*.mp4;*.dng;*.cr2;*.nef;*.arw|所有文件|*.*"),
            ArchivePath);
        if (files is not null)
        {
            ProcessPickedFiles(files);
        }
    }

    [RelayCommand]
    private void RemoveManualItem(ManualSelectedItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            services.ScopeService.RemoveManualItem(ArchivePath, item.RelativePath);
            LoadManualSelectionsFromDb();
            RecalculateScopeSummary();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to remove manual item: {ex.Message}");
        }
    }

    public Action? OpenManualModalAction { get; set; }

    [RelayCommand]
    private void OpenManualModal()
    {
        LoadManualSelectionsFromDb();
        if (OpenManualModalAction is not null)
        {
            OpenManualModalAction();
        }
        else
        {
            IsManualModalOpen = true;
        }
    }

    [RelayCommand]
    private void CloseManualModal()
    {
        IsManualModalOpen = false;
        RecalculateScopeSummary();
    }

    [RelayCommand]
    private void GoToSearch() => NavigateToSearchAction?.Invoke();

    public void ProcessPickedFiles(string[] files)
    {
        if (files.Length == 0)
        {
            return;
        }

        try
        {
            int added = services.ScopeService.AddPickedFiles(ArchivePath, files);
            if (added > 0)
            {
                LoadManualSelectionsFromDb();
                RecalculateScopeSummary();
                LogEntries.Add($"[INFO] 手动添加了 {added} 个文件到上传清单。");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ProcessPickedFiles error: {ex.Message}");
        }
    }

    [RelayCommand]
    private void PasteFilesFromClipboard()
    {
        string[]? files = services.DialogService.GetClipboardFiles();
        if (files is not null)
        {
            ProcessPickedFiles(files);
        }
    }

    private GooglePhotosSyncConfig BuildBaseSyncConfig() => new()
    {
        AuthMethod = AuthMethod,
        OAuthTokenCookie = OAuthCookie,
        AuthData = AuthData,
        Proxy = Proxy,
        AlbumMode = AlbumMode,
        CustomAlbumName = CustomAlbumName,
        AlbumId = AlbumId,
        Threads = Threads,
        UnlimitedQuality = UnlimitedQuality,
        StorageSaver = StorageSaver,
        LiveStrategy = LiveStrategy,
        SkipExistingFilenames = SkipExistingFilenames,
        GpmcPath = GpmcPath,
        TimeoutSeconds = TimeoutSeconds,
        AutoRetryAttempts = AutoRetryAttempts,
        RetryDelaySeconds = RetryDelaySeconds,
    };

    [RelayCommand]
    private async Task StartSyncAsync()
    {
        if (services.UpdateWorkGate.IsInstalling || IsSyncing)
        {
            return;
        }

        if (IsPaused)
        {
            int totalDone = UploadedCount + SkippedCount;
            int totalFiles = services.SessionService.ActivePlanTotalFiles > 0
                ? services.SessionService.ActivePlanTotalFiles
                : (totalDone + FailedCount);
            string msg = services.Localizer.Format(
                "GooglePhotosConfirmTerminateAndStartNew",
                "检测到当前已有未完成的上传方案（已完成 {0}/{1} 项，失败 {2} 项）。\n\n是否结束当前方案并开始新的上传方案？",
                totalDone,
                totalFiles,
                FailedCount);
            string title = services.Localizer.GetString("GooglePhotosConfirmTerminateTitle", "方案切换确认");

            if (!services.DialogService.Confirm(msg, title))
            {
                return;
            }

            services.SessionService.TerminatePlan();
            ResetTransferUi();
            LogEntries.Add("[INFO] 已结束前一个暂停方案，正在初始化新方案...");
        }

        if (!EnsureCredential())
        {
            return;
        }

        GooglePhotosSyncConfig config = BuildBaseSyncConfig();
        config.ScopeMode = ScopeMode;
        config.DateRangeStart = ScopeDateFrom;
        config.DateRangeEnd = ScopeDateTo?.AddDays(1).AddTicks(-1);
        config.SelectedSubfolders = SubfolderTreeBuilder.CollectSelected(FolderTree);
        config.Filters = BuildScopeFilters(ScopeDateFrom, ScopeDateTo);
        config.ManualSelectedPaths = null;
        config.CustomTargetPath = CustomTargetPath;

        ResetTransferUi();
        IsSyncing = true;
        ProgressText = progressSticky.Set("GooglePreparing", "正在准备上传...");
        SetPhase("starting", "GoogleStarting", "启动中...");

        var sink = new SyncSink(this);
        try
        {
            GooglePhotosSessionOutcome outcome = await services.SessionService
                .StartSyncAsync(ArchivePath, config, sink)
                .ConfigureAwait(true);

            ApplyStartOrResumeOutcome(outcome, isResume: false);
        }
        finally
        {
            IsSyncing = false;
            if (!IsPaused && phaseToken is "starting")
            {
                SetPhase("ended", "GooglePhaseEnded", "已结束");
            }
        }
    }

    [RelayCommand]
    private async Task ResumeSyncAsync()
    {
        if (services.UpdateWorkGate.IsInstalling || IsSyncing || !IsPaused)
        {
            return;
        }

        if (!EnsureCredential())
        {
            return;
        }

        List<string> remaining = services.SessionService.GetRemainingFilesForResume();
        if (remaining.Count == 0)
        {
            services.DialogService.ShowInfo(
                services.Localizer.GetString("GoogleAllDoneInfo", "当前方案的所有目标文件均已上传或跳过，无需继续上传。"),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
            IsPaused = false;
            ProgressText = progressSticky.Set("FmtGoogleAllDone", "全部已完成: 上传 {0}, 跳过 {1}, 失败 {2}", UploadedCount, SkippedCount, FailedCount);
            ProgressValue = 100;
            return;
        }

        IsSyncing = true;
        IsPaused = false;
        SetPhase("resuming", "GooglePhotosResumingPhase", "继续上传中...");
        ProgressText = progressSticky.Set("FmtGoogleResume", "正在继续上传，剩余 {0} 项...", remaining.Count);
        SpeedBytesPerSecond = 0;
        SpeedText = "--";
        EtaText = "--";
        CurrentFile = "--";
        CurrentFilePercent = 0;

        var sink = new SyncSink(this);
        try
        {
            GooglePhotosSessionOutcome outcome = await services.SessionService
                .ResumeSyncAsync(ArchivePath, BuildBaseSyncConfig(), sink)
                .ConfigureAwait(true);

            ApplyStartOrResumeOutcome(outcome, isResume: true);
        }
        finally
        {
            IsSyncing = false;
            if (!IsPaused && phaseToken is "resuming")
            {
                SetPhase("ended", "GooglePhaseEnded", "已结束");
            }
        }
    }

    private void ApplyStartOrResumeOutcome(GooglePhotosSessionOutcome outcome, bool isResume)
    {
        switch (outcome.Kind)
        {
            case GooglePhotosSessionOutcomeKind.PrepareFailed:
                services.DialogService.ShowWarning(
                    services.Localizer.Format("FmtGoogleResolveFailed", "解析上传目标文件失败: {0}", outcome.ErrorMessage ?? string.Empty),
                    services.Localizer.GetString("MsgBoxTitle", "提示"));
                break;

            case GooglePhotosSessionOutcomeKind.NoCandidates:
                services.DialogService.ShowInfo(
                    services.Localizer.GetString("GoogleNoMedia", "当前选定范围内未找到符合条件的媒体文件。"),
                    services.Localizer.GetString("MsgBoxTitle", "提示"));
                break;

            case GooglePhotosSessionOutcomeKind.Completed:
                ProgressText = progressSticky.Set("FmtGoogleSyncDone", "同步完成: 上传 {0}, 跳过 {1}, 失败 {2}", outcome.UploadedCount, outcome.SkippedCount, outcome.FailedCount);
                ProgressValue = 100;
                SetPhase("ended", "GooglePhaseEnded", "Ended");
                IsPaused = false;
                break;

            case GooglePhotosSessionOutcomeKind.Paused:
                IsPaused = true;
                SetPhase("paused", "GooglePhotosPausedPhase", "已暂停");
                UpdatePausedBanner();
                ProgressText = progressSticky.Set("FmtGooglePaused", "已暂停上传 ({0}/{1} 项已处理)", UploadedCount + SkippedCount, outcome.ActivePlanTotalFiles);
                break;

            case GooglePhotosSessionOutcomeKind.Stopped:
                ProgressText = progressSticky.Set("GoogleUserStopped", "用户已停止上传。");
                SetPhase("stopped", "GoogleStopped", "已停止");
                break;

            case GooglePhotosSessionOutcomeKind.Failed:
                ProgressText = isResume
                    ? progressSticky.Set("FmtGoogleResumeFailed", "继续上传失败: {0}", outcome.ErrorMessage ?? string.Empty)
                    : progressSticky.Set("FmtGoogleSyncFailed", "同步失败: {0}", outcome.ErrorMessage ?? string.Empty);
                SetPhase("failed", "GooglePhaseFailed", "失败");
                services.DialogService.ShowError(
                    services.Localizer.Format("FmtGoogleUploadError", "上传出错: {0}", outcome.ErrorMessage ?? string.Empty),
                    services.Localizer.GetString("GoogleSyncErrorTitle", "Google 相册同步错误"));
                break;
        }
    }

    [RelayCommand]
    private void PauseSync()
    {
        if (!CanPause)
        {
            return;
        }

        if (services.SessionService.RequestPause())
        {
            ProgressText = progressSticky.Set("GooglePausingText", "正在暂停上传...");
            SetPhase("pausing", "GooglePhotosPausingPhase", "正在暂停...");
            LogEntries.Add("[INFO] 正在暂停上传，等待底层任务安全挂起...");
        }
    }

    [RelayCommand]
    private void TerminateSession()
    {
        if (IsSyncing)
        {
            return;
        }

        string msg = services.Localizer.Format(
            "GooglePhotosConfirmTerminatePlan",
            "确定要结束当前未完成的方案吗？\n当前方案进度将被清除（已完成 {0} 项，失败 {1} 项）。",
            UploadedCount + SkippedCount,
            FailedCount);
        string title = services.Localizer.GetString("GooglePhotosConfirmTerminateTitle", "方案切换确认");

        if (services.DialogService.Confirm(msg, title))
        {
            services.SessionService.TerminatePlan();
            ResetTransferUi();
            LogEntries.Add("[INFO] 用户已手动结束当前方案。");
            ProgressText = progressSticky.Set("GooglePlanEnded", "方案已结束。已就绪新任务。");
            CurrentPhase = "--";
        }
    }

    [RelayCommand]
    private async Task RetryFailedItemsAsync()
    {
        if (services.UpdateWorkGate.IsInstalling || IsSyncing)
        {
            return;
        }

        List<string> retryTargets = services.SessionService.GetRetryableFailedFiles(out bool hasAnyFailed);
        if (!hasAnyFailed)
        {
            services.DialogService.ShowInfo(
                services.Localizer.GetString("GooglePhotosNoFailedToRetry", "暂无失败文件需要重试。"),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
            return;
        }

        if (!EnsureCredential())
        {
            return;
        }

        if (retryTargets.Count == 0)
        {
            services.DialogService.ShowWarning(
                services.Localizer.GetString("GoogleRetryMissing", "所有记录的失败文件在本地磁盘上均已不存在，无法重试。"),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
            return;
        }

        IsPaused = false;
        IsSyncing = true;
        ProgressValue = 0;
        ProgressText = progressSticky.Set("FmtGoogleRetrying", "正在重试 {0} 个失败文件...", retryTargets.Count);
        SpeedBytesPerSecond = 0;
        SpeedText = "--";
        EtaText = "--";
        CurrentFile = "--";
        SetPhase("retry", "GoogleRetryPrep", "准备重试...");
        CurrentFilePercent = 0;

        var sink = new SyncSink(this);
        try
        {
            GooglePhotosSessionOutcome outcome = await services.SessionService
                .RetryFailedAsync(ArchivePath, BuildBaseSyncConfig(), sink)
                .ConfigureAwait(true);

            switch (outcome.Kind)
            {
                case GooglePhotosSessionOutcomeKind.Completed:
                    ProgressText = progressSticky.Set("FmtGoogleRetryDone", "重试完成: 成功上传 {0}, 跳过 {1}, 仍失败 {2}", outcome.UploadedCount, outcome.SkippedCount, outcome.FailedCount);
                    ProgressValue = 100;
                    SetPhase("ended", "GooglePhaseEnded", "Ended");
                    break;

                case GooglePhotosSessionOutcomeKind.Stopped:
                    ProgressText = progressSticky.Set("GoogleRetryStopped", "重试操作已停止。");
                    SetPhase("stopped", "GoogleStopped", "已停止");
                    break;

                case GooglePhotosSessionOutcomeKind.Failed:
                    ProgressText = progressSticky.Set("FmtGoogleRetryFailed", "重试失败: {0}", outcome.ErrorMessage ?? string.Empty);
                    SetPhase("failed", "GooglePhaseFailed", "失败");
                    services.DialogService.ShowError(
                        services.Localizer.Format("FmtGoogleRetryError", "重试出错: {0}", outcome.ErrorMessage ?? string.Empty),
                        services.Localizer.GetString("GoogleRetryErrorTitle", "Google 相册重试错误"));
                    break;
            }
        }
        finally
        {
            IsSyncing = false;
            if (services.SessionService.IsPaused)
            {
                IsPaused = true;
                UpdatePausedBanner();
                SetPhase("paused", "GooglePhotosPausedPhase", "已暂停");
                ProgressText = progressSticky.Set(
                    "FmtGooglePausedRemain",
                    "已暂停 ({0}/{1} 项已处理，剩余失败 {2} 项)",
                    UploadedCount + SkippedCount,
                    services.SessionService.ActivePlanTotalFiles,
                    FailedCount);
            }
            else if (phaseToken is "retry")
            {
                SetPhase("ended", "GooglePhaseEnded", "已结束");
            }
        }
    }

    [RelayCommand]
    private void CancelSync()
    {
        IsPaused = false;
        services.SessionService.RequestCancel();
        if (!IsSyncing)
        {
            SetPhase("stopped", "GoogleStopped", "已停止");
            ProgressText = progressSticky.Set("GoogleUserStopped", "用户已停止上传。");
        }
    }

    [RelayCommand]
    private void ClearLogs() => LogEntries.Clear();

    private (List<string> existing, List<string> missing) FilterDetailPaths(object? parameter)
    {
        var items = new List<(string FullPath, string SourcePath)>();
        if (parameter is TransferItemDetail singleItem)
        {
            items.Add((singleItem.FullPath, singleItem.SourcePath));
        }
        else if (parameter is System.Collections.IEnumerable enumerable)
        {
            foreach (object? element in enumerable)
            {
                if (element is TransferItemDetail item)
                {
                    items.Add((item.FullPath, item.SourcePath));
                }
            }
        }

        var (existing, missing) = GooglePhotosScopeService.PartitionExistingAndMissingPaths(items, ArchivePath);
        if (missing.Count > 0)
        {
            services.DialogService.ShowWarning(
                UiText.MissingFiles(missing.Count, missing),
                services.Localizer.GetString("MsgFileNotFound", "文件不存在"));
        }

        return (existing, missing);
    }

    [RelayCommand]
    private void OpenDetail(object? selectedItems)
    {
        var (existing, _) = FilterDetailPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.OpenFiles(existing);
        }
    }

    [RelayCommand]
    private void OpenWithDetail(object? selectedItems)
    {
        var (existing, _) = FilterDetailPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.OpenWith(existing[0], GetMainWindowHandle());
        }
    }

    [RelayCommand]
    private void CopyDetail(object? selectedItems)
    {
        var (existing, _) = FilterDetailPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.CopyFilesToClipboard(existing);
        }
    }

    [RelayCommand]
    private void CopyPathDetail(object? selectedItems)
    {
        var (existing, missing) = FilterDetailPaths(selectedItems);
        var allTargeted = existing.Concat(missing).ToList();
        if (allTargeted.Count > 0)
        {
            ShellServices.CopyPathsToClipboard(allTargeted);
        }
    }

    [RelayCommand]
    private void ShowInExplorerDetail(object? selectedItems)
    {
        var (existing, _) = FilterDetailPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.ShowInExplorer(existing);
        }
    }

    [RelayCommand]
    private void PropertiesDetail(object? selectedItems)
    {
        var (existing, _) = FilterDetailPaths(selectedItems);
        if (existing.Count > 0)
        {
            ShellServices.ShowProperties(existing, GetMainWindowHandle());
        }
    }

    private static IntPtr GetMainWindowHandle()
    {
        Window? window = Application.Current.MainWindow;
        return window is not null ? new System.Windows.Interop.WindowInteropHelper(window).Handle : IntPtr.Zero;
    }

    private sealed class SyncSink(GooglePhotosSyncViewModel vm) : IGooglePhotosSyncSink
    {
        public void OnLog(string message) =>
            vm.services.Dispatcher.Post(() => vm.LogEntries.Add(message));

        public void OnPreparationProgress(GooglePhotosPreparationProgress s)
        {
            vm.services.Dispatcher.Post(() =>
            {
                string stage = vm.services.Localizer.GetString("GoogleCheckingFiles", "正在检查上传文件");
                vm.ProgressText = s.TotalFiles is int total
                    ? vm.progressSticky.Set("FmtGooglePreparingCount", "{0}：{1:N0} / {2:N0} 项", stage, s.ProcessedFiles, total)
                    : vm.progressSticky.Set("FmtGoogleScanningCheckingCount", "正在准备上传：已扫描 {0:N0} 项，已检查 {1:N0} 项", s.ScannedFiles, s.ProcessedFiles);
                vm.ProgressValue = s.TotalFiles is > 0 ? 100d * s.ProcessedFiles / s.TotalFiles.Value : 0;
                vm.CurrentFile = string.IsNullOrEmpty(s.CurrentFile) ? "--" : s.CurrentFile;
                vm.SetPhase("starting", "GooglePreparing", "正在准备上传...");
            });
        }

        public void OnProgress(GooglePhotosProgressView p)
        {
            vm.services.Dispatcher.Post(() =>
            {
                if (p.ProgressKey != "FmtGoogleRetryProgress")
                {
                    vm.UploadedCount = p.UploadedCount;
                    vm.SkippedCount = p.SkippedCount;
                    vm.FailedCount = p.FailedCount;
                }

                vm.RemainingFilesCount = p.RemainingCount;
                vm.TransferredSizeText = p.TransferredSizeText;
                vm.SpeedBytesPerSecond = p.SpeedBytesPerSecond;
                vm.SpeedText = p.SpeedText;
                vm.CurrentFile = p.CurrentFile;

                if (p.IsFinalizing)
                {
                    if (p.SuppressFinalizationUpdate)
                    {
                        return;
                    }

                    vm.phaseToken = p.PhaseToken;
                    vm.IsProgressIndeterminate = p.IsIndeterminate;
                    vm.ProgressValue = p.ProgressPercent;
                    vm.CurrentPhase = p.CurrentPhase;
                    vm.EtaText = "--";
                    vm.ProgressText = vm.progressSticky.Set(p.ProgressKey, p.ProgressFallback, p.ProgressArgs);
                    return;
                }

                vm.IsProgressIndeterminate = false;
                vm.ProgressValue = p.ProgressPercent;
                vm.phaseToken = p.PhaseToken;
                vm.CurrentPhase = p.CurrentPhase;
                vm.CurrentFilePercent = p.CurrentFilePercent;
                vm.ProgressText = vm.progressSticky.Set(p.ProgressKey, p.ProgressFallback, p.ProgressArgs);
                if (p.Eta is TimeSpan eta)
                {
                    vm.EtaText = UiText.Eta(eta);
                }
            });
        }

        public void OnItemProcessed(GooglePhotosSyncItemRecord record, bool removedFromFailed, bool updatedExistingFailed, bool isRetry)
        {
            var detailItem = new TransferItemDetail
            {
                SourcePath = record.SourcePath,
                TargetPath = record.TargetPath,
                FullPath = record.FullPath,
                FileSizeText = record.FileSizeText,
                StatusText = record.StatusText,
                Details = record.Details,
            };

            vm.services.Dispatcher.Post(() =>
            {
                if (removedFromFailed)
                {
                    TransferItemDetail? existingFailed = vm.failedDetails.FirstOrDefault(f =>
                        string.Equals(f.FullPath, record.FullPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f.SourcePath, record.SourcePath, StringComparison.OrdinalIgnoreCase));
                    if (existingFailed is not null)
                    {
                        vm.failedDetails.Remove(existingFailed);
                        if (vm.IsDetailModalOpen && vm.currentDetailView == GooglePhotosDetailViewType.Failed)
                        {
                            vm.DetailItems.Remove(existingFailed);
                        }

                        vm.FailedCount = vm.failedDetails.Count;
                    }
                }

                switch (record.Kind)
                {
                    case GooglePhotosSyncItemKind.Uploaded:
                        vm.uploadedDetails.Add(detailItem);
                        if (isRetry)
                        {
                            vm.UploadedCount++;
                        }

                        if (vm.IsDetailModalOpen && vm.currentDetailView == GooglePhotosDetailViewType.Uploaded)
                        {
                            vm.DetailItems.Add(detailItem);
                        }

                        break;

                    case GooglePhotosSyncItemKind.Skipped:
                        vm.skippedDetails.Add(detailItem);
                        if (isRetry)
                        {
                            vm.SkippedCount++;
                        }

                        if (vm.IsDetailModalOpen && vm.currentDetailView == GooglePhotosDetailViewType.Skipped)
                        {
                            vm.DetailItems.Add(detailItem);
                        }

                        break;

                    case GooglePhotosSyncItemKind.Failed:
                        if (updatedExistingFailed)
                        {
                            TransferItemDetail? existing = vm.failedDetails.FirstOrDefault(f =>
                                string.Equals(f.FullPath, record.FullPath, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(f.SourcePath, record.SourcePath, StringComparison.OrdinalIgnoreCase));
                            if (existing is not null)
                            {
                                existing.Details = record.Details;
                            }
                        }
                        else
                        {
                            vm.failedDetails.Add(detailItem);
                            if (isRetry)
                            {
                                vm.FailedCount = vm.failedDetails.Count;
                            }

                            if (vm.IsDetailModalOpen && vm.currentDetailView == GooglePhotosDetailViewType.Failed)
                            {
                                vm.DetailItems.Add(detailItem);
                            }
                        }

                        break;
                }
            });
        }
    }
}
