using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.AppServices.Main;
using PicHarbor.Core.Device;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;
using PicHarbor.Gui.Config;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public UpdateViewModel Updates { get; } = new();

    public bool HasUpdateBlockingWork => IsAnyTaskRunning || IsAnyModalOpen || libraryCheckRunning ||
        BackupVM.StartBackupCommand.IsRunning || AndroidBackupVM.StartBackupCommand.IsRunning ||
        IPhoneSyncVM.StartExportCommand.IsRunning || AndroidSyncVM.StartSyncCommand.IsRunning ||
        GooglePhotosVM.StartSyncCommand.IsRunning || GooglePhotosVM.ResumeSyncCommand.IsRunning ||
        GooglePhotosVM.RetryFailedItemsCommand.IsRunning ||
        SettingsVM.IsCheckingLibrary || SettingsVM.IsSyncing || SettingsVM.IsPruning ||
        SettingsVM.IsRepairing;

    public string UpdateBlockingReason => IsAnyTaskRunning ||
        BackupVM.StartBackupCommand.IsRunning || AndroidBackupVM.StartBackupCommand.IsRunning ||
        IPhoneSyncVM.StartExportCommand.IsRunning || AndroidSyncVM.StartSyncCommand.IsRunning ||
        GooglePhotosVM.StartSyncCommand.IsRunning || GooglePhotosVM.ResumeSyncCommand.IsRunning || GooglePhotosVM.RetryFailedItemsCommand.IsRunning
            ? App.GetString("UpdateWaitingTransfers", "等待备份或同步任务安全结束，可取消本次安装。")
            : libraryCheckRunning || SettingsVM.IsCheckingLibrary
                ? App.GetString("UpdateWaitingLibrary", "正在停止后台图库自检，可取消本次安装。")
                : SettingsVM.IsSyncing || SettingsVM.IsPruning || SettingsVM.IsRepairing
                    ? App.GetString("UpdateWaitingMaintenance", "等待图库维护操作安全结束，可取消本次安装。")
                    : App.GetString("UpdateWaitingDialog", "请先关闭打开的弹窗，或取消本次安装。");

    public void PrepareForUpdateInstallation() => SettingsVM.CancelLibraryCheckCommand.Execute(null);
    private readonly DispatcherTimer deviceProbeTimer;
    private readonly Dictionary<string, string> telemetryBatches = new();
    private bool isInitializing = true;
    private readonly IDeviceMonitorService deviceMonitor;
    private readonly ITransferTaskRegistry transferRegistry;
    private bool libraryCheckRunning;
    private string lastMemberState = "";
    private DateTimeOffset nextMemberProbe;
    private CancellationTokenSource? manualThumbnailCts;

    [ObservableProperty]
    private int selectedTabIndex = 0;

    [ObservableProperty]
    private int backupSubTabIndex = 0;

    [ObservableProperty]
    private int syncSubTabIndex = 0;

    [ObservableProperty]
    private int settingsSubTabIndex = 0;

    [ObservableProperty]
    private int selectedDeviceIndex = 0; // 0 for iPhone, 1 for Android

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalOpen))]
    private bool isScopeModalOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalOpen))]
    private bool isRenameModalOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalOpen))]
    private bool isAndroidFtpModalOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalOpen))]
    private bool isImageViewerOpen = false;

    [ObservableProperty]
    private string viewerImageTitle = "";

    [ObservableProperty]
    private string viewerImageDetails = "";

    [ObservableProperty]
    private System.Windows.Media.ImageSource? viewerImageSource;

    [ObservableProperty]
    private string viewerImagePath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyModalOpen))]
    private bool isUnifiedManualModalOpen = false;

    public ObservableCollection<ManualSelectedItemViewModel> UnifiedManualSelectedItems => IPhoneSyncVM.ManualSelectedItems;

    public string UnifiedManualSelectionCountText =>
        string.Format(App.GetString("ScopeManualCountText", "已选 {0} 项媒体"), UnifiedManualSelectedItems.Count);

    [ObservableProperty]
    private bool isTaskManagerOpen = false;

    public ObservableCollection<TransferTaskCardViewModel> TaskCards { get; } = new();

    public bool HasVisibleTaskCard => transferRegistry.Current.HasVisibleCard;

    /// <summary>
    /// 是否显示右下角的「任务中心」悬浮球。
    /// </summary>
    /// <remarks>
    /// 图库页（索引 1）是纯浏览场景，悬浮球会遮挡内容，因此<b>始终隐藏</b>；
    /// 其余页面维持原逻辑（备份页常驻，其它页在有可见任务卡片时显示）。
    /// </remarks>
    public bool ShowTaskBall => SelectedTabIndex != 1 && (SelectedTabIndex == 0 || HasVisibleTaskCard);

    public string TotalSpeedText => transferRegistry.Current.TotalSpeedText;

    public string TotalRemainingFilesText => transferRegistry.Current.TotalRemainingFilesText;

    [ObservableProperty]
    private string deviceCustomName = "";

    [ObservableProperty]
    private bool isDeviceConnected = false;

    [ObservableProperty]
    private string deviceStatusText = "未检测到 iPhone (USB/AFC)";

    public static string DefaultArchivePath =>
        LibraryStorageService.GetLibraryRootForDrive(LibraryStorageService.GetDefaultDriveLetter());

    [ObservableProperty]
    private string destinationPath = string.Empty;

    [ObservableProperty]
    private string currentLanguage = "zh-CN";

    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationService.SupportedLanguages;

    public BackupViewModel BackupVM { get; }
    public AndroidBackupViewModel AndroidBackupVM { get; }
    public IPhoneSyncViewModel IPhoneSyncVM { get; } = new();
    public AndroidSyncViewModel AndroidSyncVM { get; } = new();
    public GooglePhotosSyncViewModel GooglePhotosVM { get; } = new();
    public StatusViewModel StatusVM { get; } = new();
    public SearchViewModel SearchVM { get; } = new();
    public ReorganizeViewModel ReorganizeVM { get; } = new();
    public SyncFolderMaintenanceViewModel SyncFolderMaintenanceVM { get; } = new();
    public SettingsViewModel SettingsVM { get; }

    public WirelessLinkViewModel Wireless { get; } = new();

    public MainViewModel()
    {
        (deviceMonitor, transferRegistry) = MainServiceFactory.Create();

        BackupVM = new BackupViewModel(OnDestinationPathUpdatedFromBackup);
        AndroidBackupVM = new AndroidBackupViewModel(OnDestinationPathUpdatedFromBackup);
        SettingsVM = new SettingsViewModel(OnDestinationPathUpdatedFromBackup);

        var config = AppSettings.Load();
        if (!string.IsNullOrWhiteSpace(config.DestinationPath))
        {
            destinationPath = config.DestinationPath.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(config.PrimaryDriveLetter))
        {
            destinationPath = LibraryStorageService.GetLibraryRootForDrive(config.PrimaryDriveLetter);
        }
        else
        {
            destinationPath = !string.IsNullOrWhiteSpace(SettingsVM.ArchivePath)
                ? SettingsVM.ArchivePath
                : DefaultArchivePath;
        }

        string initLang = !string.IsNullOrWhiteSpace(config.CurrentLanguage)
            ? config.CurrentLanguage
            : LocalizationService.DefaultLanguageCode;
        currentLanguage = initLang;
        LocalizationService.SwitchLanguage(initLang);

        // Link SearchVM to IPhoneSyncVM, AndroidSyncVM and GooglePhotosVM for manual selection coordination
        SearchVM.IPhoneSyncVM = IPhoneSyncVM;
        SearchVM.AndroidSyncVM = AndroidSyncVM;
        SearchVM.GooglePhotosVM = GooglePhotosVM;

        // Wire navigation callbacks
        BackupVM.NavigateToSettingsAction = () => SelectedTabIndex = 3;
        AndroidBackupVM.NavigateToSettingsAction = () => SelectedTabIndex = 3;
        IPhoneSyncVM.NavigateToSettingsAction = () => SelectedTabIndex = 3;
        AndroidSyncVM.NavigateToSettingsAction = () => SelectedTabIndex = 3;
        GooglePhotosVM.NavigateToSettingsAction = () =>
        {
            SelectedTabIndex = 3;
            SettingsSubTabIndex = 2; // Jump directly to Engine & Network sub-tab
        };
        GooglePhotosVM.NavigateToSearchAction = () => SelectedTabIndex = 1;
        SettingsVM.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.HeifInstalled)
                or nameof(SettingsViewModel.HevcInstalled)
                or nameof(SettingsViewModel.CodecProbeCompleted))
            {
                SearchVM.ShowAppleCodecNotice = SettingsVM.CodecMissing;
            }
        };

        // Keep Android FTP connection parameters synchronized between Backup and Sync
        AndroidBackupVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(AndroidBackupViewModel.AndroidFtpHost)) AndroidSyncVM.AndroidFtpHost = AndroidBackupVM.AndroidFtpHost;
            if (e.PropertyName == nameof(AndroidBackupViewModel.AndroidFtpPort)) AndroidSyncVM.AndroidFtpPort = AndroidBackupVM.AndroidFtpPort;
            if (e.PropertyName == nameof(AndroidBackupViewModel.AndroidFtpUser)) AndroidSyncVM.AndroidFtpUser = AndroidBackupVM.AndroidFtpUser;
            if (e.PropertyName == nameof(AndroidBackupViewModel.AndroidFtpPassword)) AndroidSyncVM.AndroidFtpPassword = AndroidBackupVM.AndroidFtpPassword;
        };
        AndroidSyncVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(AndroidSyncViewModel.AndroidFtpHost)) AndroidBackupVM.AndroidFtpHost = AndroidSyncVM.AndroidFtpHost;
            if (e.PropertyName == nameof(AndroidSyncViewModel.AndroidFtpPort)) AndroidBackupVM.AndroidFtpPort = AndroidSyncVM.AndroidFtpPort;
            if (e.PropertyName == nameof(AndroidSyncViewModel.AndroidFtpUser)) AndroidBackupVM.AndroidFtpUser = AndroidSyncVM.AndroidFtpUser;
            if (e.PropertyName == nameof(AndroidSyncViewModel.AndroidFtpPassword)) AndroidBackupVM.AndroidFtpPassword = AndroidSyncVM.AndroidFtpPassword;
        };
        SettingsVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.GooglePhotosProxy)) GooglePhotosVM.Proxy = SettingsVM.GooglePhotosProxy;
            if (e.PropertyName == nameof(SettingsViewModel.GooglePhotosThreads)) GooglePhotosVM.Threads = SettingsVM.GooglePhotosThreads;
            if (e.PropertyName == nameof(SettingsViewModel.GooglePhotosTimeoutSeconds)) GooglePhotosVM.TimeoutSeconds = SettingsVM.GooglePhotosTimeoutSeconds;
            if (e.PropertyName == nameof(SettingsViewModel.GooglePhotosAutoRetryAttempts)) GooglePhotosVM.AutoRetryAttempts = SettingsVM.GooglePhotosAutoRetryAttempts;
            if (e.PropertyName == nameof(SettingsViewModel.SelectedGooglePhotosQualityIndex))
            {
                GooglePhotosVM.UnlimitedQuality = SettingsVM.SelectedGooglePhotosQualityIndex == 0;
                GooglePhotosVM.StorageSaver = SettingsVM.SelectedGooglePhotosQualityIndex == 2;
            }
            if (e.PropertyName == nameof(SettingsViewModel.GooglePhotosSkipExistingFilenames))
            {
                GooglePhotosVM.SkipExistingFilenames = SettingsVM.GooglePhotosSkipExistingFilenames;
            }
            if (e.PropertyName == nameof(SettingsViewModel.SelectedGooglePhotosLiveStrategyIndex))
            {
                GooglePhotosVM.LiveStrategy = SettingsVM.SelectedGooglePhotosLiveStrategyIndex switch
                {
                    1 => GooglePhotosLiveStrategy.Motion,
                    2 => GooglePhotosLiveStrategy.ApplePair,
                    3 => GooglePhotosLiveStrategy.AppleReconcile,
                    _ => GooglePhotosLiveStrategy.Automatic,
                };
            }
            if (e.PropertyName is nameof(SettingsViewModel.SelectedScheme) or nameof(SettingsViewModel.GroupMediaByDevice))
            {
                ApplyWirelessArchive();
            }
        };

        Wireless.ChooseArchive = path =>
        {
            if (!string.Equals(DestinationPath, path, StringComparison.OrdinalIgnoreCase))
            {
                DestinationPath = path;
            }
            else
            {
                ApplyWirelessArchive();
            }
        };
        Wireless.TransferCompleted = () => RunOnUi(OnTransferFinished);
        Wireless.TransferStateChanged += () => RunOnUi(NotifyTaskChanged);
        Wireless.ActivatePairingPage = () => { SelectedTabIndex = 0; SelectedDeviceIndex = 2; };
        Wireless.CurrentIphoneUdid = () => string.IsNullOrWhiteSpace(BackupVM.DeviceUdid) ? IPhoneSyncVM.DeviceUdid : BackupVM.DeviceUdid;
        AndroidBackupVM.BoundWirelessCodes = Wireless.AndroidCodes;

        CreateTaskCards();
        SettingsVM.LibraryChanged += () =>
        {
            _ = SearchVM.SearchCommand.ExecuteAsync(null);
            _ = StatusVM.RefreshStatsCommand.ExecuteAsync(null);
        };
        SettingsVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.IsCheckingLibrary) or nameof(SettingsViewModel.LibraryCheckProgressText))
            {
                OnPropertyChanged(nameof(IsLibraryCheckRunning));
                OnPropertyChanged(nameof(LibraryCheckBannerText));
            }
        };



        BackupVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(BackupViewModel.IsDetailModalOpen)) NotifyModalChanged();
            if (e.PropertyName is nameof(BackupViewModel.IsTransferring) or nameof(BackupViewModel.ProgressPercentage) or nameof(BackupViewModel.SpeedText) or nameof(BackupViewModel.RemainingFilesCount) or nameof(BackupViewModel.CurrentFileName) or nameof(BackupViewModel.CopiedCount) or nameof(BackupViewModel.SkippedCount) or nameof(BackupViewModel.FailedCount))
            {
                NotifyTaskChanged();
                if (BackupVM.IsTransferring) SettingsVM.CancelLibraryCheckCommand.Execute(null);
                if (e.PropertyName == nameof(BackupViewModel.IsTransferring) && !BackupVM.IsTransferring)
                {
                    RunOnUi(OnTransferFinished);
                }
            }
        };
        AndroidBackupVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(AndroidBackupViewModel.IsDetailModalOpen)) NotifyModalChanged();
            if (e.PropertyName is nameof(AndroidBackupViewModel.IsTransferring) or nameof(AndroidBackupViewModel.ProgressPercentage) or nameof(AndroidBackupViewModel.SpeedText) or nameof(AndroidBackupViewModel.RemainingFilesCount) or nameof(AndroidBackupViewModel.CurrentFileName) or nameof(AndroidBackupViewModel.CopiedCount) or nameof(AndroidBackupViewModel.SkippedCount) or nameof(AndroidBackupViewModel.FailedCount))
            {
                NotifyTaskChanged();
                if (AndroidBackupVM.IsTransferring) SettingsVM.CancelLibraryCheckCommand.Execute(null);
                if (e.PropertyName == nameof(AndroidBackupViewModel.IsTransferring) && !AndroidBackupVM.IsTransferring)
                {
                    RunOnUi(OnTransferFinished);
                }
            }
        };
        GooglePhotosVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(GooglePhotosSyncViewModel.IsDetailModalOpen) or nameof(GooglePhotosSyncViewModel.IsManualModalOpen)) NotifyModalChanged();
            if (e.PropertyName is nameof(GooglePhotosSyncViewModel.IsSyncing) or nameof(GooglePhotosSyncViewModel.ProgressValue) or nameof(GooglePhotosSyncViewModel.ProgressText) or nameof(GooglePhotosSyncViewModel.CurrentPhase) or nameof(GooglePhotosSyncViewModel.SpeedText) or nameof(GooglePhotosSyncViewModel.RemainingFilesCount) or nameof(GooglePhotosSyncViewModel.CurrentFile) or nameof(GooglePhotosSyncViewModel.UploadedCount) or nameof(GooglePhotosSyncViewModel.SkippedCount) or nameof(GooglePhotosSyncViewModel.FailedCount) or nameof(GooglePhotosSyncViewModel.RetryFailedLabel))
            {
                NotifyTaskChanged();
                if (e.PropertyName == nameof(GooglePhotosSyncViewModel.IsSyncing) && !GooglePhotosVM.IsSyncing)
                {
                    OnTransferFinished();
                }
            }
        };
        AndroidSyncVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(AndroidSyncViewModel.IsDetailModalOpen) or nameof(AndroidSyncViewModel.IsPreflightModalOpen) or nameof(AndroidSyncViewModel.IsManualModalOpen)) NotifyModalChanged();
            if (e.PropertyName is nameof(AndroidSyncViewModel.IsSyncing) or nameof(AndroidSyncViewModel.ProgressValue) or nameof(AndroidSyncViewModel.ProgressText) or nameof(AndroidSyncViewModel.SpeedText) or nameof(AndroidSyncViewModel.RemainingFilesCount) or nameof(AndroidSyncViewModel.CopiedCount) or nameof(AndroidSyncViewModel.SkippedCount) or nameof(AndroidSyncViewModel.FailedCount))
            {
                NotifyTaskChanged();
                if (e.PropertyName == nameof(AndroidSyncViewModel.IsSyncing) && !AndroidSyncVM.IsSyncing)
                {
                    OnTransferFinished();
                }
            }
        };
        IPhoneSyncVM.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName is nameof(IPhoneSyncViewModel.IsPreflightModalOpen) or nameof(IPhoneSyncViewModel.IsManualModalOpen)) NotifyModalChanged();
            if (e.PropertyName is nameof(IPhoneSyncViewModel.IsExporting) or nameof(IPhoneSyncViewModel.ProgressValue) or nameof(IPhoneSyncViewModel.ProgressText) or nameof(IPhoneSyncViewModel.SpeedText) or nameof(IPhoneSyncViewModel.RemainingFilesCount) or nameof(IPhoneSyncViewModel.CopiedCount) or nameof(IPhoneSyncViewModel.SkippedCount) or nameof(IPhoneSyncViewModel.FailedCount))
            {
                NotifyTaskChanged();
                if (e.PropertyName == nameof(IPhoneSyncViewModel.IsExporting) && !IPhoneSyncVM.IsExporting)
                {
                    OnTransferFinished();
                }
            }
        };

        // Wire unified manual selection modal across all devices
        AndroidBackupVM.OpenManualModalAction = () => OpenUnifiedManualModal();
        IPhoneSyncVM.OpenManualModalAction = () => OpenUnifiedManualModal();
        AndroidSyncVM.OpenManualModalAction = () => OpenUnifiedManualModal();
        GooglePhotosVM.OpenManualModalAction = () => OpenUnifiedManualModal();
        IPhoneSyncVM.ManualSelectedItems.CollectionChanged += (s, e) =>
        {
            OnPropertyChanged(nameof(UnifiedManualSelectionCountText));
            IPhoneSyncVM.UpdateManualSelectionTexts();
            AndroidSyncVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);
            GooglePhotosVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);
            SearchVM?.NotifyManualSelectionsChanged();
        };
        IPhoneSyncVM.ManualSelectionsReloaded += (_, _) => RequestUnifiedManualThumbnails();

        // Initial sync of selections from db
        IPhoneSyncVM.LoadManualSelectionsFromDb();
        AndroidSyncVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);
        GooglePhotosVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);

        // Sync initial destination path across all sub-ViewModels
        isInitializing = false;
        SyncDestinationPath(DestinationPath);
        ApplyWirelessArchive();
        Wireless.Start();


        deviceMonitor.StatusChanged += OnDeviceMonitorStatusChanged;
        deviceMonitor.Start();

        ApplyLanguageToViewModels();

        // Initial probe
        _ = ProbeDeviceStatusAsync();
        _ = CheckLibraryOnChangeAsync();
    }

    private void ApplyLanguageToViewModels()
    {
        if (!IsDeviceConnected)
        {
            DeviceStatusText = deviceMonitor.ReformatCurrentStatus().StatusText;
        }

        IPhoneSyncVM.OnLanguageChanged();
        AndroidSyncVM.OnLanguageChanged();
        GooglePhotosVM.OnLanguageChanged();
        SearchVM.OnLanguageChanged();
        SettingsVM.OnLanguageChanged();
        BackupVM.OnLanguageChanged();
        AndroidBackupVM.OnLanguageChanged();
        ReorganizeVM.OnLanguageChanged();
        RefreshTaskCards();
        OnPropertyChanged(nameof(ActiveTaskTitle));
        OnPropertyChanged(nameof(ActiveTaskSpeedText));
        OnPropertyChanged(nameof(ActiveTaskStep1Text));
        OnPropertyChanged(nameof(ActiveTaskStep2Text));
        OnPropertyChanged(nameof(ActiveTaskStep3Text));
        OnPropertyChanged(nameof(ActiveTaskStep4Text));
    }

    /// <summary>把动作派发回 UI 线程执行。</summary>
    /// <remarks>
    /// 传输收尾（<c>IsTransferring = false</c>）发生在后台线程（<c>Task.Run + ConfigureAwait(false)</c>），
    /// 而这里的处理器会触发 <c>AsyncRelayCommand</c> 的 CanExecute 重算，进而访问 ButtonBase 等 UI 对象——
    /// 必须切回 UI 线程，否则抛「调用线程无法访问此对象」。
    /// </remarks>
    private void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action);
        }
    }

    public bool IsLibraryCheckRunning => libraryCheckRunning || SettingsVM.IsCheckingLibrary;

    public string LibraryCheckBannerText => !string.IsNullOrWhiteSpace(SettingsVM.LibraryCheckProgressText)
        ? SettingsVM.LibraryCheckProgressText
        : App.GetString("LibraryCheckInProgress", "图库自检中…");

    private async Task CheckLibraryOnChangeAsync()
    {
        if (PicHarbor.Gui.Updates.UpdateWorkGate.IsInstalling) return;
        if (libraryCheckRunning || BackupVM.IsTransferring || AndroidBackupVM.IsTransferring || ProtectedMediaSession.IsLocked) return;
        if (!File.Exists(PicHarbor.Core.Journal.TransferJournal.ResolveDatabasePath(DestinationPath))) return;
        libraryCheckRunning = true;
        OnPropertyChanged(nameof(IsLibraryCheckRunning));
        OnPropertyChanged(nameof(LibraryCheckBannerText));
        try
        {
            using (var upgrade = PicHarbor.Core.Journal.TransferJournal.Open(DestinationPath)) { }
            var catalog = new LibraryCatalog(DestinationPath);
            foreach (var member in catalog.Members.Where(m => Directory.Exists(m.Root)))
                if (!await BackupPreferences.EnsureArchiveProtectionAsync(member.Root))
                { SettingsVM.LibraryCheckStatus = App.GetString("LibraryProtectionUnavailable", "无法确认图库保护状态，请先解锁或修复应用锁。"); return; }
            string state = string.Join("|", catalog.Members.Select(m => m.StorageId + ":" + Directory.Exists(m.Root)));
            if (state == lastMemberState) return;
            if (PicHarbor.Gui.Updates.UpdateWorkGate.IsInstalling) return;
            await SettingsVM.RunLibraryCheckAsync(catalog);
            if (!PicHarbor.Gui.Updates.UpdateWorkGate.IsInstalling) lastMemberState = state;
            _ = StatusVM.ForceRefreshStatsAsync();
        }
        catch (Exception ex) { SettingsVM.LibraryCheckStatus = ex.Message; }
        finally
        {
            libraryCheckRunning = false;
            OnPropertyChanged(nameof(IsLibraryCheckRunning));
            OnPropertyChanged(nameof(LibraryCheckBannerText));
        }
    }

    private void OnTransferFinished()
    {
        lastMemberState = "";
        _ = CheckLibraryOnChangeAsync();
        _ = StatusVM.ForceRefreshStatsAsync();
        BackupVM.RefreshDriveSpace();
        AndroidBackupVM.RefreshDriveSpace();
        if (SelectedTabIndex == 3 && SettingsSubTabIndex == 3)
        {
            _ = SettingsVM.RefreshDbMetricsCommand.ExecuteAsync(null);
        }
    }

    public void NotifyModalChanged()
    {
        OnPropertyChanged(nameof(IsDetailModalOpen));
        OnPropertyChanged(nameof(ActiveDetailModalTitle));
        OnPropertyChanged(nameof(ActiveDetailItems));
        OnPropertyChanged(nameof(IsAnyModalOpen));
        OnPropertyChanged(nameof(ShowGoogleFailedRetry));
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ShowTaskBall));
        if (value == 0)
        {
            _ = StatusVM.RefreshStatsIfStaleAsync();
            BackupVM.RefreshDriveSpace();
            AndroidBackupVM.RefreshDriveSpace();
        }
        else if (value == 3 && SettingsSubTabIndex == 3)
        {
            _ = SettingsVM.RefreshDbMetricsCommand.ExecuteAsync(null);
            SettingsVM.RefreshNearDuplicateSummary();
        }
    }

    partial void OnBackupSubTabIndexChanged(int value)
    {
        _ = StatusVM.RefreshStatsIfStaleAsync();
        BackupVM.RefreshDriveSpace();
        AndroidBackupVM.RefreshDriveSpace();
    }

    partial void OnSettingsSubTabIndexChanged(int value)
    {
        if (value == 3 && SelectedTabIndex == 3)
        {
            _ = SettingsVM.RefreshDbMetricsCommand.ExecuteAsync(null);
            SettingsVM.RefreshNearDuplicateSummary();
        }
    }

    partial void OnSelectedDeviceIndexChanged(int value)
    {
        if (value == 2 && !Wireless.Enabled) Wireless.Enabled = true;
        _ = StatusVM.RefreshStatsIfStaleAsync();
        BackupVM.RefreshDriveSpace();
        AndroidBackupVM.RefreshDriveSpace();
    }

    public void NotifyTaskChanged()
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(NotifyTaskChanged);
            return;
        }

        RefreshTaskCards();
        OnPropertyChanged(nameof(IsAnyTaskRunning));
        OnPropertyChanged(nameof(TotalSpeedText));
        OnPropertyChanged(nameof(TotalRemainingFilesText));
        OnPropertyChanged(nameof(HasVisibleTaskCard));
        OnPropertyChanged(nameof(ShowTaskBall));
        OnPropertyChanged(nameof(HasPreviousTaskRun));
        OnPropertyChanged(nameof(HasActiveOrPreviousTask));
        OnPropertyChanged(nameof(ShowEmptyTaskWaitingPrompt));
        OnPropertyChanged(nameof(ActiveTaskTitle));
        OnPropertyChanged(nameof(ActiveTaskProgressPercentage));
        OnPropertyChanged(nameof(ActiveTaskProgressPercentText));
        OnPropertyChanged(nameof(ActiveTaskSpeedText));
        OnPropertyChanged(nameof(ActiveTaskRemainingFilesText));
        OnPropertyChanged(nameof(ActiveTaskCurrentFileName));
        OnPropertyChanged(nameof(ActiveTaskStep1Status));
        OnPropertyChanged(nameof(ActiveTaskStep1Text));
        OnPropertyChanged(nameof(ActiveTaskStep2Status));
        OnPropertyChanged(nameof(ActiveTaskStep2Text));
        OnPropertyChanged(nameof(ActiveTaskStep3Status));
        OnPropertyChanged(nameof(ActiveTaskStep3Text));
        OnPropertyChanged(nameof(ActiveTaskStep4Status));
        OnPropertyChanged(nameof(ActiveTaskStep4Text));
        OnPropertyChanged(nameof(ActiveTaskCopiedCount));
        OnPropertyChanged(nameof(ActiveTaskSkippedCount));
        OnPropertyChanged(nameof(ActiveTaskFailedCount));
    }

    [RelayCommand]
    private void OpenCodecSettings()
    {
        SettingsVM.IsCodecCardCollapsed = false;
        SelectedTabIndex = 3;
        SettingsSubTabIndex = 1;
    }

    partial void OnDestinationPathChanged(string value)
    {
        if (isInitializing)
        {
            return;
        }

        SyncDestinationPath(value);
        ApplyWirelessArchive();
        SaveConfig();
    }

    private void ApplyWirelessArchive()
    {
        if (SettingsVM is null)
        {
            return;
        }

        Wireless.UseArchive(DestinationPath, ParseOrganizeScheme(SettingsVM.SelectedScheme ?? ""), SettingsVM.GroupMediaByDevice);
    }

    private void SaveConfig()
    {
        var config = AppSettings.Load();
        config.DestinationPath = DestinationPath;
        config.CurrentLanguage = CurrentLanguage;
        AppSettings.Save(config);
    }

    private void OnDestinationPathUpdatedFromBackup(string newPath)
    {
        if (isInitializing)
        {
            return;
        }

        if (DestinationPath != newPath)
        {
            if (!File.Exists(PicHarbor.Core.Journal.TransferJournal.ResolveDatabasePath(newPath)) &&
                (File.Exists(PicHarbor.Core.Journal.TransferJournal.ResolveDatabasePath(DestinationPath)) || LibraryCatalog.HasCachedCatalog(DestinationPath)))
            {
                try
                {
                    var previous = new LibraryCatalog(DestinationPath);
                    using (var created = PicHarbor.Core.Journal.TransferJournal.Open(newPath)) { }
                    previous.Include(newPath);
                }
                catch (Exception ex)
                {
                    if (SettingsVM is not null)
                    {
                        SettingsVM.LibraryCheckStatus = ex.Message;
                    }
                    return;
                }
            }
            DestinationPath = newPath;
        }
    }

    private void SyncDestinationPath(string path)
    {
        if (BackupVM is not null) BackupVM.DestinationPath = path;
        if (AndroidBackupVM is not null) AndroidBackupVM.DestinationPath = path;
        IPhoneSyncVM.ArchivePath = path;
        AndroidSyncVM.ArchivePath = path;
        GooglePhotosVM.ArchivePath = path;
        StatusVM.DatabasePath = path;
        SearchVM.ArchivePath = path;
        ReorganizeVM.ArchivePath = path;
        SyncFolderMaintenanceVM.ArchivePath = path;
        if (SettingsVM is not null) SettingsVM.ArchivePath = path;

        // Auto refresh stats and search if directory exists
        if (Directory.Exists(path))
        {
            _ = StatusVM.RefreshStatsCommand.ExecuteAsync(null);
            _ = SearchVM.SearchCommand.ExecuteAsync(null);
            BackupVM?.RefreshDriveSpace();
            AndroidBackupVM?.RefreshDriveSpace();
            if (SelectedTabIndex == 3 && SettingsSubTabIndex == 3 && SettingsVM is not null)
            {
                _ = SettingsVM.RefreshDbMetricsCommand.ExecuteAsync(null);
            }
        }
    }

    private Task ProbeDeviceStatusAsync() => deviceMonitor.RefreshAsync();

    private void OnDeviceMonitorStatusChanged(object? sender, DeviceMonitorSnapshot snapshot)
    {
        RunOnUi(() => ApplyDeviceSnapshot(snapshot));
        if (DateTimeOffset.UtcNow >= nextMemberProbe)
        {
            nextMemberProbe = DateTimeOffset.UtcNow.AddSeconds(10);
            RunOnUi(() => _ = CheckLibraryOnChangeAsync());
        }
    }

    private void ApplyDeviceSnapshot(DeviceMonitorSnapshot snapshot)
    {
        IsDeviceConnected = snapshot.IsConnected;
        DeviceStatusText = snapshot.StatusText;
        if (snapshot.IsConnected)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.DeviceName))
            {
                IPhoneSyncVM.DeviceModel = snapshot.DeviceName;
                BackupVM.SetDetectedDevice(snapshot.DeviceName, snapshot.Udid);
            }
            if (!string.IsNullOrWhiteSpace(snapshot.Udid))
            {
                // Key the restore chain by UDID (sticky folder name, per-device journal records).
                IPhoneSyncVM.ApplyDeviceIdentity(snapshot.Udid, snapshot.DeviceName, snapshot.ProductType);
                Wireless.NoteCableUdid(snapshot.Udid);
            }
        }
    }

    [RelayCommand]
    private void SwitchLanguage(string culture)
    {
        if (Remote.RemoteServices.Intercept("CurrentLanguage")) return;
        CurrentLanguage = culture;
        App.SwitchLanguage(culture);
        ApplyLanguageToViewModels();
        SaveConfig();
        _ = ProbeDeviceStatusAsync();
    }

    [RelayCommand]
    private void OpenGitHub() => OpenBrowserUrl(AppLinks.GitHub);

    [RelayCommand]
    private void OpenOfficialWebsite() => OpenBrowserUrl(AppLinks.OfficialWebsite);

    [RelayCommand]
    private void OpenLicense() => OpenBrowserUrl(AppLinks.License);

    [RelayCommand]
    private void OpenAcknowledgements() => OpenBrowserUrl(AppLinks.Acknowledgements);

    [RelayCommand]
    private void OpenUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            OpenBrowserUrl(url);
        }
    }

    private static void OpenBrowserUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open URL '{url}': {ex.Message}");
        }
    }

    public bool IsDetailModalOpen
    {
        get =>
            BackupVM.IsDetailModalOpen ||
            AndroidBackupVM.IsDetailModalOpen ||
            GooglePhotosVM.IsDetailModalOpen ||
            AndroidSyncVM.IsDetailModalOpen;
        set
        {
            if (!value)
            {
                CloseActiveDetailModal();
            }
        }
    }

    [ObservableProperty]
    private TransferItemDetail? selectedDetailItem;

    public string ActiveDetailModalTitle
    {
        get
        {
            if (AndroidBackupVM.IsDetailModalOpen) return AndroidBackupVM.DetailModalTitle;
            if (GooglePhotosVM.IsDetailModalOpen) return GooglePhotosVM.DetailModalTitle;
            if (AndroidSyncVM.IsDetailModalOpen) return AndroidSyncVM.DetailModalTitle;
            return BackupVM.DetailModalTitle;
        }
    }

    public System.Collections.ObjectModel.ObservableCollection<TransferItemDetail> ActiveDetailItems
    {
        get
        {
            if (AndroidBackupVM.IsDetailModalOpen) return AndroidBackupVM.DetailItems;
            if (GooglePhotosVM.IsDetailModalOpen) return GooglePhotosVM.DetailItems;
            if (AndroidSyncVM.IsDetailModalOpen) return AndroidSyncVM.DetailItems;
            return BackupVM.DetailItems;
        }
    }

    public bool ShowGoogleFailedRetry => GooglePhotosVM.IsFailedDetailOpen;

    [RelayCommand]
    private async Task RetryGoogleFailedItemsAsync()
    {
        if (!GooglePhotosVM.CanRetryFailed) return;
        CloseActiveDetailModal();
        await GooglePhotosVM.RetryFailedItemsCommand.ExecuteAsync(null);
    }

    public bool IsAnyModalOpen =>
        IsDetailModalOpen ||
        IsScopeModalOpen ||
        IsRenameModalOpen ||
        IsAndroidFtpModalOpen ||
        IsImageViewerOpen ||
        IsUnifiedManualModalOpen ||
        IPhoneSyncVM.IsPreflightModalOpen ||
        AndroidSyncVM.IsPreflightModalOpen ||
        IPhoneSyncVM.IsManualModalOpen ||
        AndroidSyncVM.IsManualModalOpen ||
        GooglePhotosVM.IsManualModalOpen;

    [RelayCommand]
    public void CloseActiveDetailModal()
    {
        BackupVM.CloseDetailModalCommand.Execute(null);
        AndroidBackupVM.CloseDetailModalCommand.Execute(null);
        GooglePhotosVM.CloseDetailModalCommand.Execute(null);
        AndroidSyncVM.CloseDetailModalCommand.Execute(null);
        OnPropertyChanged(nameof(IsDetailModalOpen));
        OnPropertyChanged(nameof(ActiveDetailModalTitle));
        OnPropertyChanged(nameof(ActiveDetailItems));
        OnPropertyChanged(nameof(IsAnyModalOpen));
    }

    [RelayCommand]
    private void OpenPairingSettings() { SelectedTabIndex = 3; SettingsSubTabIndex = 0; }

    [RelayCommand]
    private void OpenScopeModal()
    {
        if (SelectedDeviceIndex == 2) { Wireless.OpenWirelessScopeCommand.Execute(null); return; }
        IsScopeModalOpen = true;
        if (SelectedDeviceIndex == 1)
        {
            AndroidBackupVM.UpdateScopeSummarySentence();
            if (AndroidBackupVM.Albums.Count == 0 && !AndroidBackupVM.IsScanningAlbums)
            {
                _ = AndroidBackupVM.ScanAlbumsCommand.ExecuteAsync(null);
            }
        }
    }

    [RelayCommand]
    private void CloseScopeModal() => IsScopeModalOpen = false;

    // Image Viewer Commands
    [RelayCommand]
    public void CloseImageViewer()
    {
        IsImageViewerOpen = false;
        ViewerImageSource = null;
        ViewerImagePath = "";
    }

    [RelayCommand]
    public void OpenViewerInExplorer()
    {
        if (!string.IsNullOrEmpty(ViewerImagePath) && File.Exists(ViewerImagePath))
        {
            ShellServices.ShowInExplorer(new[] { ViewerImagePath });
        }
    }

    [RelayCommand]
    public void OpenViewerInExternalApp()
    {
        if (!string.IsNullOrEmpty(ViewerImagePath) && File.Exists(ViewerImagePath))
        {
            ShellServices.OpenFiles(new[] { ViewerImagePath });
        }
    }

    public void OpenImageViewer(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            ViewerImagePath = path;
            ViewerImageTitle = Path.GetFileName(path);
            var fi = new FileInfo(path);
            ViewerImageDetails = $"{ByteSize.Humanize(fi.Length)} · {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}";

            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path);
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            ViewerImageSource = bitmap;
            IsImageViewerOpen = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OpenImageViewer error: {ex.Message}");
            ShellServices.OpenFiles(new[] { path });
        }
    }

    // Unified Manual Selection Modal Commands
    [RelayCommand]
    public void OpenUnifiedManualModal()
    {
        IPhoneSyncVM.LoadManualSelectionsFromDb();
        AndroidSyncVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);
        GooglePhotosVM.SyncWithUnifiedManualSelections(IPhoneSyncVM.ManualSelectedItems);
        OnPropertyChanged(nameof(UnifiedManualSelectionCountText));
        OnPropertyChanged(nameof(UnifiedManualSelectedItems));
        SearchVM?.NotifyManualSelectionsChanged();
        IsUnifiedManualModalOpen = true;
        RequestUnifiedManualThumbnails();
    }

    [RelayCommand]
    public void CloseUnifiedManualModal()
    {
        IsUnifiedManualModalOpen = false;
        manualThumbnailCts?.Cancel();
    }

    private void RequestUnifiedManualThumbnails()
    {
        if (!IsUnifiedManualModalOpen)
        {
            return;
        }

        manualThumbnailCts?.Cancel();
        manualThumbnailCts = new CancellationTokenSource();
        _ = FillUnifiedManualThumbnailsAsync(manualThumbnailCts.Token);
    }

    private async Task FillUnifiedManualThumbnailsAsync(CancellationToken cancellationToken)
    {
        List<ManualSelectedItemViewModel> pending = new();
        foreach (ManualSelectedItemViewModel item in IPhoneSyncVM.ManualSelectedItems.ToList())
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (item.ThumbnailImage is not null || string.IsNullOrWhiteSpace(item.FullPath))
            {
                continue;
            }

            ImageSource? known = SearchVM.FindLoadedThumbnail(item.FullPath);
            if (known is not null)
            {
                item.ThumbnailImage = known;
                continue;
            }

            if (File.Exists(item.FullPath))
            {
                pending.Add(item);
            }
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 6),
            CancellationToken = cancellationToken
        };

        try
        {
            await Parallel.ForEachAsync(pending, parallelOptions, async (item, token) =>
            {
                ImageSource? thumb = await SearchViewModel.CreateListThumbnailAsync(item.FullPath, token).ConfigureAwait(false);
                if (thumb is null || token.IsCancellationRequested || Application.Current is null)
                {
                    return;
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        item.ThumbnailImage = thumb;
                    }
                }, DispatcherPriority.Background);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    public void ClearUnifiedManualItems()
    {
        IPhoneSyncVM.ClearAllManualSelectionsCommand.Execute(null);
        AndroidSyncVM.ClearAllManualSelectionsCommand.Execute(null);
        GooglePhotosVM.ClearAllManualSelectionsCommand.Execute(null);
        OnPropertyChanged(nameof(UnifiedManualSelectionCountText));
        SearchVM?.NotifyManualSelectionsChanged();
    }

    [RelayCommand]
    public void RemoveUnifiedManualItem(ManualSelectedItemViewModel? item)
    {
        if (item is null) return;
        IPhoneSyncVM.RemoveManualItemCommand.Execute(item);
        AndroidSyncVM.RemoveManualItemCommand.Execute(item);
        GooglePhotosVM.RemoveManualItemCommand.Execute(item);
        OnPropertyChanged(nameof(UnifiedManualSelectionCountText));
        SearchVM?.NotifyManualSelectionsChanged();
    }

    [RelayCommand]
    public void PickFilesForUnifiedManual()
    {
        var ofd = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = App.GetString("MediaPickFilter", "媒体文件|*.jpg;*.jpeg;*.png;*.heic;*.mp4;*.mov;*.dng;*.raw|所有文件|*.*")
        };
        if (ofd.ShowDialog() == true && ofd.FileNames.Length > 0)
        {
            AddFilesToUnifiedManual(ofd.FileNames);
        }
    }

    public void AddFilesToUnifiedManual(IEnumerable<string> filePaths)
    {
        var relPaths = new List<string>();
        foreach (var p in filePaths)
        {
            string rel = !string.IsNullOrWhiteSpace(DestinationPath) && p.StartsWith(DestinationPath, StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(DestinationPath, p).Replace('\\', '/')
                : Path.GetFileName(p);
            relPaths.Add(rel);
        }

        SearchVM?.AddItemsToManualSelection(relPaths);
        OnPropertyChanged(nameof(UnifiedManualSelectionCountText));
        OnPropertyChanged(nameof(UnifiedManualSelectedItems));
    }

    [RelayCommand]
    public void OpenRenameModal()
    {
        DeviceCustomName = SelectedDeviceIndex == 0 ? BackupVM.DetectedDeviceModel : AndroidBackupVM.DetectedDeviceModel;
        OnPropertyChanged(nameof(ArchiveFolderReadonlyText));
        IsRenameModalOpen = true;
    }

    /// <summary>
    /// 重命名弹窗里只读展示的归档文件夹名——它<b>不随显示名改变</b>，避免已有文件与新文件落进不同目录。
    /// </summary>
    public string ArchiveFolderReadonlyText
    {
        get
        {
            string folder = SelectedDeviceIndex == 0 ? BackupVM.DeviceSubdir : AndroidBackupVM.DeviceSubdir;
            return string.IsNullOrWhiteSpace(folder)
                ? App.GetString("ArchiveFolderNotSet", "首次备份时确定")
                : folder;
        }
    }

    [RelayCommand]
    public async Task SaveRenameModalAsync()
    {
        if (!string.IsNullOrWhiteSpace(DeviceCustomName))
        {
            string clean = DeviceCustomName.Trim();
            if (SelectedDeviceIndex == 0)
            {
                // iPhone：只改显示名，绝不触碰归档文件夹名。
                BackupVM.ApplyUserDisplayName(clean);
                BackupVM.SaveAndroidConfig();
                // Same device (UDID unchanged): migrate legacy name-keyed rows to the new alias.
                IPhoneSyncVM.ApplyDeviceIdentity(IPhoneSyncVM.DeviceUdid, clean, null);
                await PersistDeviceNameAsync(BackupVM.DestinationPath, IPhoneSyncVM.DeviceUdid, clean).ConfigureAwait(true);
            }
            else
            {
                AndroidBackupVM.DetectedDeviceModel = clean;
                AndroidBackupVM.SaveConfig();
                await PersistDeviceNameAsync(AndroidBackupVM.DestinationPath, AndroidBackupVM.CurrentDeviceUid, clean).ConfigureAwait(true);
            }
        }

        IsRenameModalOpen = false;
    }

    /// <summary>
    /// 把显示名写回归档库。<b>只改显示名，绝不触碰归档目录名</b>——归档目录名参与 manifest
    /// 的相对路径，改动会让已有文件与新备份文件落进不同目录。
    /// </summary>
    private async Task PersistDeviceNameAsync(string? archivePath, string? udid, string name)
    {
        if (string.IsNullOrWhiteSpace(archivePath) ||
            string.IsNullOrWhiteSpace(udid) ||
            !System.IO.Directory.Exists(archivePath))
        {
            return;
        }

        try
        {
            bool updated = await PicHarbor.Core.Search.ArchiveRepository
                .UpdateDeviceNameAsync(archivePath, udid, name)
                .ConfigureAwait(true);

            if (!updated)
            {
                MessageBox.Show(
                    App.GetString("RenameNameTaken", "该名称已被另一台设备使用，请换一个。"),
                    App.GetString("MsgBoxTitle", "提示"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch
        {
            // 写库失败不影响界面显示。
        }
    }

    [RelayCommand]
    public void CloseRenameModal() => IsRenameModalOpen = false;

    [RelayCommand]
    public async Task RefreshDeviceAsync()
    {
        if (SelectedDeviceIndex == 0)
        {
            await ProbeDeviceStatusAsync();
        }
        else
        {
            await AndroidBackupVM.TestConnectionCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    public void NavigateToAndroidSync()
    {
        SelectedTabIndex = 2;
        SyncSubTabIndex = 1;
    }

    [RelayCommand]
    public void OpenWirelessLink()
    {
        SelectedTabIndex = 0;
        SelectedDeviceIndex = 2;
        if (!Wireless.Enabled)
        {
            Wireless.Enabled = true;
        }

        if (!Wireless.ShowPairing)
        {
            Wireless.OpenConnectionInfoCommand.Execute(null);
        }
    }

    private static OrganizeScheme ParseOrganizeScheme(string schemeText)
    {
        if (schemeText.StartsWith("year-month", StringComparison.Ordinal)) return OrganizeScheme.YearMonth;
        if (schemeText.StartsWith("year", StringComparison.Ordinal)) return OrganizeScheme.Year;
        if (schemeText.StartsWith("day", StringComparison.Ordinal)) return OrganizeScheme.Day;
        if (schemeText.StartsWith("flat", StringComparison.Ordinal)) return OrganizeScheme.Flat;
        return OrganizeScheme.Month;
    }

    [RelayCommand]
    public void OpenAndroidFtpModal() => IsAndroidFtpModalOpen = true;

    [RelayCommand]
    public void CloseAndroidFtpModal() => IsAndroidFtpModalOpen = false;

    /// <summary>
    /// 打开 FTP 弹窗时静默读一次手机端已有的唯一码并填入设备标识（失败不打扰，
    /// 因为用户可能还没把 FTP 参数填好）。
    /// </summary>
    partial void OnIsAndroidFtpModalOpenChanged(bool value)
    {
        if (value)
        {
            _ = AndroidBackupVM.ReadDeviceIdentityAsync(silent: true);
        }
    }

    [RelayCommand]
    public void OpenTaskManager()
    {
        NotifyTaskChanged();
        IsTaskManagerOpen = true;
    }

    private void CreateTaskCards()
    {
        TaskCards.Add(MakeCard(
            "iphone-backup",
            true,
            () => { if (BackupVM.IsTransferring) BackupVM.StopBackupCommand.Execute(null); },
            () => BackupVM.ShowCopiedDetailsCommand.Execute(null),
            () => BackupVM.ShowSkippedDetailsCommand.Execute(null),
            () => BackupVM.ShowFailedDetailsCommand.Execute(null)));
        TaskCards.Add(MakeCard(
            "android-backup",
            true,
            () => { if (AndroidBackupVM.IsTransferring) AndroidBackupVM.CancelBackupCommand.Execute(null); },
            () => AndroidBackupVM.ShowCopiedDetailsCommand.Execute(null),
            () => AndroidBackupVM.ShowSkippedDetailsCommand.Execute(null),
            () => AndroidBackupVM.ShowFailedDetailsCommand.Execute(null)));
        TaskCards.Add(MakeCard(
            "google",
            true,
            () => { if (GooglePhotosVM.IsSyncing || GooglePhotosVM.IsPaused) GooglePhotosVM.CancelSyncCommand.Execute(null); },
            () => GooglePhotosVM.ShowUploadedDetailsCommand.Execute(null),
            () => GooglePhotosVM.ShowSkippedDetailsCommand.Execute(null),
            () => GooglePhotosVM.ShowFailedDetailsCommand.Execute(null),
            () => GooglePhotosVM.RetryFailedItemsCommand.ExecuteAsync(null)));
        TaskCards.Add(MakeCard(
            "iphone-sync",
            false,
            () => { if (IPhoneSyncVM.IsExporting) IPhoneSyncVM.CancelExportCommand.Execute(null); },
            null,
            null,
            null));
        TaskCards.Add(MakeCard(
            "android-sync",
            true,
            () => { if (AndroidSyncVM.IsSyncing) AndroidSyncVM.CancelSyncCommand.Execute(null); },
            () => AndroidSyncVM.ShowCopiedDetailsCommand.Execute(null),
            () => AndroidSyncVM.ShowSkippedDetailsCommand.Execute(null),
            () => AndroidSyncVM.ShowFailedDetailsCommand.Execute(null)));
        TaskCards.Add(MakeCard(
            "wireless-transfer",
            false,
            () => Wireless.StopActiveTransfer(),
            null,
            null,
            null));

        RegisterTransferTasks();
    }

    private void RegisterTransferTasks()
    {
        transferRegistry.Register("iphone-backup", () =>
        {
            string name = string.IsNullOrWhiteSpace(BackupVM.DetectedDeviceModel) ? "iPhone" : BackupVM.DetectedDeviceModel;
            bool running = BackupVM.IsTransferring;
            bool paused = running && BackupVM.PauseGate.IsPaused;
            bool pausing = running && BackupVM.PauseGate.IsPauseRequested && !paused;
            return new TransferTaskSnapshot(
                Key: "iphone-backup",
                IsRunning: running,
                IsPaused: paused,
                IsPausing: pausing,
                SupportsPause: true,
                SupportsResume: true,
                Title: $"{name} {App.GetString("TaskBackupSuffix", "备份")}",
                Progress: BackupVM.ProgressPercentage,
                ProgressText: BackupVM.ProgressText,
                SpeedText: BackupVM.SpeedText,
                SpeedBytesPerSecond: BackupVM.SpeedBytesPerSecond,
                RemainingFilesCount: BackupVM.RemainingFilesCount,
                CopiedCount: BackupVM.CopiedCount,
                SkippedCount: BackupVM.SkippedCount,
                FailedCount: BackupVM.FailedCount,
                CopiedLabel: App.GetString("TaskCopied", "已复制"),
                CopiedDetailsLabel: App.GetString("BtnCopiedDetails", "已复制明细"));
        });

        transferRegistry.Register("android-backup", () =>
        {
            string name = string.IsNullOrWhiteSpace(AndroidBackupVM.DetectedDeviceModel) ? "Android" : AndroidBackupVM.DetectedDeviceModel;
            bool running = AndroidBackupVM.IsTransferring;
            bool paused = running && AndroidBackupVM.PauseGate.IsPaused;
            bool pausing = running && AndroidBackupVM.PauseGate.IsPauseRequested && !paused;
            return new TransferTaskSnapshot(
                Key: "android-backup",
                IsRunning: running,
                IsPaused: paused,
                IsPausing: pausing,
                SupportsPause: true,
                SupportsResume: true,
                Title: $"{name} {App.GetString("TaskBackupSuffix", "备份")}",
                Progress: AndroidBackupVM.ProgressPercentage,
                ProgressText: AndroidBackupVM.ProgressText,
                SpeedText: AndroidBackupVM.SpeedText,
                SpeedBytesPerSecond: AndroidBackupVM.SpeedBytesPerSecond,
                RemainingFilesCount: AndroidBackupVM.RemainingFilesCount,
                CopiedCount: AndroidBackupVM.CopiedCount,
                SkippedCount: AndroidBackupVM.SkippedCount,
                FailedCount: AndroidBackupVM.FailedCount,
                CopiedLabel: App.GetString("TaskCopied", "已复制"),
                CopiedDetailsLabel: App.GetString("BtnCopiedDetails", "已复制明细"));
        });

        transferRegistry.Register("google", () => new TransferTaskSnapshot(
            Key: "google",
            IsRunning: GooglePhotosVM.IsSyncing,
            IsPaused: GooglePhotosVM.IsPaused,
            IsPausing: GooglePhotosVM.IsPausing,
            SupportsPause: GooglePhotosVM.CanPause,
            SupportsResume: GooglePhotosVM.CanResume,
            Title: App.GetString("TaskGooglePhotos", "Google 相册"),
            Progress: GooglePhotosVM.ProgressValue,
            ProgressText: GooglePhotosVM.ProgressText,
            SpeedText: GooglePhotosVM.SpeedText,
            SpeedBytesPerSecond: GooglePhotosVM.SpeedBytesPerSecond,
            RemainingFilesCount: GooglePhotosVM.RemainingFilesCount,
            CopiedCount: GooglePhotosVM.UploadedCount,
            SkippedCount: GooglePhotosVM.SkippedCount,
            FailedCount: GooglePhotosVM.FailedCount,
            CopiedLabel: App.GetString("TaskUploaded", "已上传"),
            CopiedDetailsLabel: App.GetString("BtnUploadedDetails", "已上传明细"),
            RunningStateText: GooglePhotosVM.IsFinalizing ? GooglePhotosVM.CurrentPhase : null,
            IsProgressIndeterminate: GooglePhotosVM.IsSyncing && GooglePhotosVM.IsProgressIndeterminate,
            CanRetryFailed: GooglePhotosVM.CanRetryFailed,
            RetryFailedLabel: GooglePhotosVM.RetryFailedLabel));

        transferRegistry.Register("iphone-sync", () =>
        {
            bool running = IPhoneSyncVM.IsExporting;
            bool paused = running && IPhoneSyncVM.PauseGate.IsPaused;
            bool pausing = running && IPhoneSyncVM.PauseGate.IsPauseRequested && !paused;
            return new TransferTaskSnapshot(
                Key: "iphone-sync",
                IsRunning: running,
                IsPaused: paused,
                IsPausing: pausing,
                SupportsPause: true,
                SupportsResume: true,
                Title: App.GetString("TaskSyncIPhone", "同步到 iPhone"),
                Progress: IPhoneSyncVM.ProgressValue,
                ProgressText: IPhoneSyncVM.ProgressText,
                SpeedText: IPhoneSyncVM.SpeedText,
                SpeedBytesPerSecond: IPhoneSyncVM.SpeedBytesPerSecond,
                RemainingFilesCount: IPhoneSyncVM.RemainingFilesCount,
                CopiedCount: IPhoneSyncVM.CopiedCount,
                SkippedCount: IPhoneSyncVM.SkippedCount,
                FailedCount: IPhoneSyncVM.FailedCount,
                CopiedLabel: App.GetString("TaskCopied", "已复制"),
                CopiedDetailsLabel: App.GetString("BtnCopiedDetails", "已复制明细"));
        });

        transferRegistry.Register("android-sync", () =>
        {
            bool running = AndroidSyncVM.IsSyncing;
            bool paused = running && AndroidSyncVM.PauseGate.IsPaused;
            bool pausing = running && AndroidSyncVM.PauseGate.IsPauseRequested && !paused;
            return new TransferTaskSnapshot(
                Key: "android-sync",
                IsRunning: running,
                IsPaused: paused,
                IsPausing: pausing,
                SupportsPause: true,
                SupportsResume: true,
                Title: App.GetString("TaskSyncAndroid", "同步到 Android"),
                Progress: AndroidSyncVM.ProgressValue,
                ProgressText: AndroidSyncVM.ProgressText,
                SpeedText: AndroidSyncVM.SpeedText,
                SpeedBytesPerSecond: AndroidSyncVM.SpeedBytesPerSecond,
                RemainingFilesCount: AndroidSyncVM.RemainingFilesCount,
                CopiedCount: AndroidSyncVM.CopiedCount,
                SkippedCount: AndroidSyncVM.SkippedCount,
                FailedCount: AndroidSyncVM.FailedCount,
                CopiedLabel: App.GetString("TaskCopied", "已复制"),
                CopiedDetailsLabel: App.GetString("BtnCopiedDetails", "已复制明细"));
        });

        transferRegistry.Register("wireless-transfer", () => Wireless.BuildTransferTaskSnapshot());
    }

    private TransferTaskCardViewModel MakeCard(
        string key,
        bool hasDetails,
        Action stop,
        Action? copied,
        Action? skipped,
        Action? failed,
        Func<Task>? retryFailed = null)
    {
        TransferTaskCardViewModel card = null!;
        card = new TransferTaskCardViewModel(
            key,
            hasDetails,
            stop,
            copied is null ? null : () => { copied(); NotifyModalChanged(); },
            skipped is null ? null : () => { skipped(); NotifyModalChanged(); },
            failed is null ? null : () => { failed(); NotifyModalChanged(); },
            () => DismissTaskCard(card), retryFailed,
            () =>
            {
                if (key == "google") GooglePhotosVM.PauseSyncCommand.Execute(null);
                else GetPauseGate(key)?.Pause();
            },
            async () =>
            {
                if (key == "google") await GooglePhotosVM.ResumeSyncCommand.ExecuteAsync(null);
                else GetPauseGate(key)?.Resume();
            });
        if (GetPauseGate(key) is { } gate) gate.StateChanged += NotifyTaskChanged;
        return card;
    }

    private PicHarbor.Core.Transfer.TransferPauseGate? GetPauseGate(string key) => key switch
    {
        "iphone-backup" => BackupVM.PauseGate,
        "android-backup" => AndroidBackupVM.PauseGate,
        "iphone-sync" => IPhoneSyncVM.PauseGate,
        "android-sync" => AndroidSyncVM.PauseGate,
        _ => null
    };

    private void DismissTaskCard(TransferTaskCardViewModel card)
    {
        if (!transferRegistry.Dismiss(card.Key))
        {
            return;
        }

        card.Dismissed = true;
        card.IsShown = false;
        OnPropertyChanged(nameof(HasVisibleTaskCard));
        OnPropertyChanged(nameof(ShowTaskBall));
    }

    private void RefreshTaskCards()
    {
        if (TaskCards.Count < 5)
        {
            return;
        }

        TransferTasksSummary summary = transferRegistry.Refresh();
        for (int i = 0; i < summary.Cards.Count && i < TaskCards.Count; i++)
        {
            ApplyCardState(TaskCards[i], summary.Cards[i]);
        }

        OnPropertyChanged(nameof(HasVisibleTaskCard));
        OnPropertyChanged(nameof(ShowTaskBall));
    }

    private void ApplyCardState(TransferTaskCardViewModel card, TransferTaskCardState state)
    {
        if ((state.JustStarted || state.JustFinished) && state.TelemetryBatchId is { } batch)
        {
            _ = Remote.RemoteServices.ObserveAsync("backup.batch", new System.Text.Json.Nodes.JsonObject
            {
                ["status"] = state.IsRunning ? "active" : state.FailedCount > 0 ? "failed" : "completed",
                ["source"] = "manual",
                ["operation"] = state.Key,
                ["resource_total"] = state.CopiedCount + state.SkippedCount + state.FailedCount,
                ["resource_success"] = state.CopiedCount + state.SkippedCount,
                ["resource_failed"] = state.FailedCount
            }, batch);
        }

        if (state.JustFinished && state.CopiedCount + state.FailedCount > 0)
        {
            _ = Remote.RemoteServices.Runtime.CallAsync("event", new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = state.FailedCount > 0 ? "backup_failure" : "backup_success"
            });
        }

        card.HasRun = state.HasRun;
        card.Dismissed = state.Dismissed;
        card.IsRunning = state.IsRunning;
        card.CanStop = state.CanStop;
        card.CanPause = state.CanPause;
        card.CanResume = state.CanResume;
        card.IsShown = state.IsShown;
        card.Title = state.Title;
        card.CopiedDetailsLabel = state.CopiedDetailsLabel;
        card.Progress = state.Progress;
        card.ProgressText = state.ProgressText;
        card.SpeedText = state.SpeedText;
        card.StateText = state.StateText;
        card.ResultText = state.ResultText;
        card.CanRetryFailed = state.CanRetryFailed;
        card.IsProgressIndeterminate = state.IsProgressIndeterminate;
        card.RetryFailedLabel = state.RetryFailedLabel;

        // Open once for each new run (also resume/retry), never on ordinary progress updates.
        if (state.JustStarted) IsTaskManagerOpen = true;
    }

    [RelayCommand]
    public void CloseTaskManager() => IsTaskManagerOpen = false;

    public int ActiveTaskCopiedCount
    {
        get
        {
            if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring)) return AndroidBackupVM.CopiedCount;
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.UploadedCount;
            if (AndroidSyncVM.IsSyncing) return AndroidSyncVM.CopiedCount;
            return BackupVM.CopiedCount;
        }
    }

    public int ActiveTaskSkippedCount
    {
        get
        {
            if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring)) return AndroidBackupVM.SkippedCount;
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.SkippedCount;
            if (AndroidSyncVM.IsSyncing) return AndroidSyncVM.SkippedCount;
            return BackupVM.SkippedCount;
        }
    }

    public int ActiveTaskFailedCount
    {
        get
        {
            if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring)) return AndroidBackupVM.FailedCount;
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.FailedCount;
            if (AndroidSyncVM.IsSyncing) return AndroidSyncVM.FailedCount;
            return BackupVM.FailedCount;
        }
    }

    [RelayCommand]
    public void ShowActiveCopiedDetails()
    {
        if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring))
        {
            AndroidBackupVM.ShowCopiedDetailsCommand.Execute(null);
        }
        else if (GooglePhotosVM.IsSyncing)
        {
            GooglePhotosVM.ShowUploadedDetailsCommand.Execute(null);
        }
        else if (AndroidSyncVM.IsSyncing)
        {
            AndroidSyncVM.ShowCopiedDetailsCommand.Execute(null);
        }
        else
        {
            BackupVM.ShowCopiedDetailsCommand.Execute(null);
        }
        OnPropertyChanged(nameof(IsDetailModalOpen));
        OnPropertyChanged(nameof(ActiveDetailModalTitle));
        OnPropertyChanged(nameof(ActiveDetailItems));
        OnPropertyChanged(nameof(IsAnyModalOpen));
    }

    [RelayCommand]
    public void ShowActiveSkippedDetails()
    {
        if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring))
        {
            AndroidBackupVM.ShowSkippedDetailsCommand.Execute(null);
        }
        else if (GooglePhotosVM.IsSyncing)
        {
            GooglePhotosVM.ShowSkippedDetailsCommand.Execute(null);
        }
        else if (AndroidSyncVM.IsSyncing)
        {
            AndroidSyncVM.ShowSkippedDetailsCommand.Execute(null);
        }
        else
        {
            BackupVM.ShowSkippedDetailsCommand.Execute(null);
        }
        OnPropertyChanged(nameof(IsDetailModalOpen));
        OnPropertyChanged(nameof(ActiveDetailModalTitle));
        OnPropertyChanged(nameof(ActiveDetailItems));
        OnPropertyChanged(nameof(IsAnyModalOpen));
    }

    [RelayCommand]
    public void ShowActiveFailedDetails()
    {
        if (AndroidBackupVM.IsTransferring || (SelectedDeviceIndex == 1 && !BackupVM.IsTransferring))
        {
            AndroidBackupVM.ShowFailedDetailsCommand.Execute(null);
        }
        else if (GooglePhotosVM.IsSyncing)
        {
            GooglePhotosVM.ShowFailedDetailsCommand.Execute(null);
        }
        else if (AndroidSyncVM.IsSyncing)
        {
            AndroidSyncVM.ShowFailedDetailsCommand.Execute(null);
        }
        else
        {
            BackupVM.ShowFailedDetailsCommand.Execute(null);
        }
        OnPropertyChanged(nameof(IsDetailModalOpen));
        OnPropertyChanged(nameof(ActiveDetailModalTitle));
        OnPropertyChanged(nameof(ActiveDetailItems));
        OnPropertyChanged(nameof(IsAnyModalOpen));
    }

    [RelayCommand]
    public void CancelActiveTask()
    {
        if (AndroidBackupVM.IsTransferring) AndroidBackupVM.CancelBackupCommand.Execute(null);
        if (BackupVM.IsTransferring) BackupVM.StopBackupCommand.Execute(null);
        if (GooglePhotosVM.IsSyncing) GooglePhotosVM.CancelSyncCommand.Execute(null);
        if (IPhoneSyncVM.IsExporting) IPhoneSyncVM.CancelExportCommand.Execute(null);
        if (AndroidSyncVM.IsSyncing) AndroidSyncVM.CancelSyncCommand.Execute(null);
    }

    public bool HasPreviousTaskRun =>
        ActiveTaskCopiedCount > 0 ||
        ActiveTaskSkippedCount > 0 ||
        ActiveTaskFailedCount > 0;

    public bool ShowEmptyTaskWaitingPrompt => !IsAnyTaskRunning && !HasPreviousTaskRun;

    public bool HasActiveOrPreviousTask => IsAnyTaskRunning || HasPreviousTaskRun;

    public bool IsAnyTaskRunning => transferRegistry.Current.IsAnyRunning;

    public string ActiveTaskTitle
    {
        get
        {
            if (IsAnyTaskRunning)
            {
                if (AndroidBackupVM.IsTransferring)
                    return string.Format(App.GetString("FmtIncrementalRunning", "{0} 增量备份 (进行中)"), string.IsNullOrWhiteSpace(AndroidBackupVM.DetectedDeviceModel) ? App.GetString("TaskAndroidDevice", "Android 设备") : AndroidBackupVM.DetectedDeviceModel);
                if (BackupVM.IsTransferring)
                    return string.Format(App.GetString("FmtIncrementalRunning", "{0} 增量备份 (进行中)"), string.IsNullOrWhiteSpace(BackupVM.DetectedDeviceModel) ? App.GetString("TaskIPhoneDevice", "iPhone 设备") : BackupVM.DetectedDeviceModel);
                if (GooglePhotosVM.IsSyncing)
                    return App.GetString("TaskGoogleRunning", "Google 相册上传与同步 (进行中)");
                if (IPhoneSyncVM.IsExporting)
                    return App.GetString("TaskIPhoneSyncRunning", "iPhone 照片导出与回传 (进行中)");
                if (AndroidSyncVM.IsSyncing)
                    return App.GetString("TaskAndroidSyncRunning", "Android 照片回传与同步 (进行中)");
                return App.GetString("TaskGenericRunning", "传输任务 (进行中)");
            }

            if (HasPreviousTaskRun)
            {
                if (SelectedDeviceIndex == 1 || AndroidBackupVM.CopiedCount > 0 || AndroidBackupVM.SkippedCount > 0)
                {
                    string model = string.IsNullOrWhiteSpace(AndroidBackupVM.DetectedDeviceModel) ? App.GetString("TaskAndroidDevice", "Android 设备") : AndroidBackupVM.DetectedDeviceModel;
                    return string.Format(App.GetString("FmtIncrementalDone", "{0} 增量备份 (已完成)"), model);
                }
                string iphoneModel = string.IsNullOrWhiteSpace(BackupVM.DetectedDeviceModel) ? App.GetString("TaskIPhoneDevice", "iPhone 设备") : BackupVM.DetectedDeviceModel;
                return string.Format(App.GetString("FmtIncrementalDone", "{0} 增量备份 (已完成)"), iphoneModel);
            }

            return App.GetString("TaskWaiting", "等待开启新任务");
        }
    }

    public double ActiveTaskProgressPercentage
    {
        get
        {
            if (AndroidBackupVM.IsTransferring) return AndroidBackupVM.ProgressPercentage;
            if (BackupVM.IsTransferring) return BackupVM.ProgressPercentage;
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.ProgressValue;
            if (IPhoneSyncVM.IsExporting) return IPhoneSyncVM.ProgressValue;
            if (AndroidSyncVM.IsSyncing) return AndroidSyncVM.ProgressValue;
            if (HasPreviousTaskRun) return 100.0;
            return 0;
        }
    }

    public string ActiveTaskProgressPercentText
    {
        get
        {
            if (IsAnyTaskRunning)
                return $"{ActiveTaskProgressPercentage:F2} %";
            if (HasPreviousTaskRun)
                return "100.00 %";
            return "--";
        }
    }

    public string ActiveTaskSpeedText
    {
        get
        {
            if (AndroidBackupVM.IsTransferring) return string.IsNullOrWhiteSpace(AndroidBackupVM.SpeedText) ? "0.0 MB/s" : AndroidBackupVM.SpeedText;
            if (BackupVM.IsTransferring) return string.IsNullOrWhiteSpace(BackupVM.SpeedText) ? "0.0 MB/s" : BackupVM.SpeedText;
            if (GooglePhotosVM.IsSyncing) return string.IsNullOrWhiteSpace(GooglePhotosVM.SpeedText) ? "--" : GooglePhotosVM.SpeedText;
            if (IPhoneSyncVM.IsExporting) return string.IsNullOrWhiteSpace(IPhoneSyncVM.SpeedText) ? "--" : IPhoneSyncVM.SpeedText;
            if (AndroidSyncVM.IsSyncing) return string.IsNullOrWhiteSpace(AndroidSyncVM.SpeedText) ? "--" : AndroidSyncVM.SpeedText;
            if (HasPreviousTaskRun) return App.GetString("TaskSpeedDone", "已完成");
            return "--";
        }
    }

    public string ActiveTaskRemainingFilesText
    {
        get
        {
            if (AndroidBackupVM.IsTransferring) return AndroidBackupVM.RemainingFilesCount > 0 ? AndroidBackupVM.RemainingFilesCount.ToString("N0") : (AndroidBackupVM.TotalFilesCount > 0 ? "0" : "--");
            if (BackupVM.IsTransferring) return BackupVM.RemainingFilesCount > 0 ? BackupVM.RemainingFilesCount.ToString("N0") : (BackupVM.TotalFilesCount > 0 ? "0" : "--");
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.RemainingFilesCount > 0 ? GooglePhotosVM.RemainingFilesCount.ToString("N0") : "--";
            if (IPhoneSyncVM.IsExporting) return IPhoneSyncVM.RemainingFilesCount > 0 ? IPhoneSyncVM.RemainingFilesCount.ToString("N0") : "--";
            if (AndroidSyncVM.IsSyncing) return AndroidSyncVM.RemainingFilesCount > 0 ? AndroidSyncVM.RemainingFilesCount.ToString("N0") : "--";
            if (HasPreviousTaskRun) return "0";
            return "--";
        }
    }

    public string ActiveTaskCurrentFileName
    {
        get
        {
            if (AndroidBackupVM.IsTransferring) return AndroidBackupVM.CurrentFileName;
            if (BackupVM.IsTransferring) return BackupVM.CurrentFileName;
            if (GooglePhotosVM.IsSyncing) return GooglePhotosVM.CurrentFile ?? "";
            return "";
        }
    }

    public string ActiveTaskStep1Status => (IsAnyTaskRunning || HasPreviousTaskRun) ? "✓" : "•••";

    public string ActiveTaskStep1Text => (IsAnyTaskRunning || HasPreviousTaskRun)
        ? App.GetString("TaskStep1ScanDone", "扫描媒体与相册清单 (完成)")
        : App.GetString("TaskStep1Scan", "扫描媒体与相册清单");

    public string ActiveTaskStep2Status
    {
        get
        {
            if (IsAnyTaskRunning) return $"{ActiveTaskProgressPercentage:F0}%";
            if (HasPreviousTaskRun) return "✓";
            return "•••";
        }
    }

    public string ActiveTaskStep2Text
    {
        get
        {
            if (IsAnyTaskRunning)
            {
                string fn = ActiveTaskCurrentFileName;
                if (!string.IsNullOrWhiteSpace(fn) && fn != "Ready" && fn != "Idle" && fn != "In progress..." && fn != "进行中...")
                {
                    return string.Format(App.GetString("TaskStep2TransferWithFile", "传输媒体文件 ({0})"), fn);
                }
                return App.GetString("TaskStep2Transfer", "传输媒体文件");
            }
            if (HasPreviousTaskRun) return App.GetString("TaskStep2TransferAllDone", "传输媒体文件 (全部传输完毕)");
            return App.GetString("TaskStep2TransferWaiting", "传输媒体文件 (等待启动)");
        }
    }

    public string ActiveTaskStep3Status
    {
        get
        {
            if (IsAnyTaskRunning) return ActiveTaskProgressPercentage >= 95 ? "✓" : (ActiveTaskProgressPercentage >= 80 ? $"{ActiveTaskProgressPercentage:F0}%" : "•••");
            if (HasPreviousTaskRun) return "✓";
            return "•••";
        }
    }

    public string ActiveTaskStep3Text => HasPreviousTaskRun
        ? App.GetString("TaskStep3ExifDone", "EXIF 拍摄时间与元数据校准 (完成)")
        : App.GetString("TaskStep3Exif", "EXIF 拍摄时间与元数据校准");

    public string ActiveTaskStep4Status
    {
        get
        {
            if (IsAnyTaskRunning) return ActiveTaskProgressPercentage >= 100 ? "✓" : "•••";
            if (HasPreviousTaskRun) return "✓";
            return "•••";
        }
    }

    public string ActiveTaskStep4Text => HasPreviousTaskRun
        ? App.GetString("TaskStep4IndexDone", "更新 SQLite 媒体库索引 (完成)")
        : App.GetString("TaskStep4Index", "更新 SQLite 媒体库索引");

    [RelayCommand]
    private void NavigateToSettings()
    {
        SelectedTabIndex = 3;
    }
}
