using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.Threading;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public enum AndroidBackupScopeMode
{
    Default,
    All,
    DateRange,
    Advanced,
}

public sealed partial class AndroidAlbumOptionViewModel : ObservableObject
{
    public Action? OnCheckChanged { get; set; }

    [ObservableProperty]
    private string displayName = string.Empty;

    [ObservableProperty]
    private string remotePath = string.Empty;

    [ObservableProperty]
    private string detailText = string.Empty;

    public int ListedFileCount { get; set; } = -1;

    public long ListedBytes { get; set; }

    private bool suppressCheckChanged;

    [ObservableProperty]
    private bool isChecked;

    [ObservableProperty]
    private bool isCustom;

    partial void OnIsCheckedChanged(bool value)
    {
        if (!suppressCheckChanged)
        {
            OnCheckChanged?.Invoke();
        }
    }

    public void SetIsCheckedSilently(bool value)
    {
        if (IsChecked != value)
        {
            suppressCheckChanged = true;
            try
            {
                IsChecked = value;
            }
            finally
            {
                suppressCheckChanged = false;
            }
        }
    }
}

public partial class AndroidBackupViewModel : ObservableObject, IDisposable
{
    private readonly Action<string>? onPathChangedCallback;
    private readonly AndroidBackupServices services;
    private readonly DebouncedAction autoConnDebouncer;
    private CancellationTokenSource? backupCts;

    public TransferPauseGate PauseGate { get; } = new();

    public Action? NavigateToSettingsAction { get; set; }

    /// <summary>Codes already issued over wireless. An empty FTP file reuses the only one.</summary>
    public Func<IReadOnlyList<string>>? BoundWirelessCodes { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullDestinationPreview))]
    [NotifyPropertyChangedFor(nameof(TargetDriveSummary))]
    [NotifyPropertyChangedFor(nameof(DestinationSubtitle))]
    private string destinationPath = MainViewModel.DefaultArchivePath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private string detectedDeviceModel = "Pixel 8";

    /// <summary>
    /// 归档文件夹名。<b>首次备份时确定后不可更改</b>——它参与 manifest 的相对路径，
    /// 改动会让已有文件与新备份文件落进不同目录。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullDestinationPreview))]
    [NotifyPropertyChangedFor(nameof(DestinationSubtitle))]
    private string deviceSubdir = string.Empty;

    private bool archiveFolderLocked;

    public string FullDestinationPreview =>
        Path.Combine(DestinationPath, LibraryStorageService.SanitizeDeviceFolderName(DeviceSubdir));

    public string DestinationSubtitle =>
        services.Localizer.Format("FmtTargetPath", "目标: {0}", FullDestinationPreview);

    public string TransferringSubtitle =>
        services.Localizer.Format("FmtTransferring", "正在传输 · {0}", SpeedText);

    public string TargetDriveSummary
    {
        get
        {
            string? root = Path.GetPathRoot(DestinationPath);
            if (string.IsNullOrEmpty(root))
            {
                return DestinationPath;
            }

            try
            {
                var d = new DriveInfo(root);
                if (d.IsReady)
                {
                    double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                    return services.Localizer.Format("FmtDriveSummary", "{0} ({1}) - 可用: {2:F1} GB", root.TrimEnd('\\'), DestinationPath, freeGb);
                }
            }
            catch
            {
                // Ignore inaccessible drive info.
            }

            return DestinationPath;
        }
    }

    public void RefreshDriveSpace() => OnPropertyChanged(nameof(TargetDriveSummary));

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(DestinationSubtitle));
        OnPropertyChanged(nameof(TransferringSubtitle));
        OnPropertyChanged(nameof(HeroPillText));
        RefreshDriveSpace();
        RefreshAlbumLabels();
        ApplyConnectionStatus();
        ApplyScanStatus();
        UpdateScopeSummarySentence();
        ApplyFileStatus();
        ApplyEta();
        if (!IsTransferring && CopiedCount == 0 && SkippedCount == 0 && FailedCount == 0)
        {
            ProgressText = progressSticky.Set("MsgReady", "准备就绪");
        }
        else if (progressSticky.HasValue)
        {
            ProgressText = progressSticky.Current;
        }
    }

    [RelayCommand]
    private void NavigateToSettings() => NavigateToSettingsAction?.Invoke();

    [RelayCommand]
    private void ResetDeviceSubdir()
    {
        if (archiveFolderLocked)
        {
            return;
        }

        DeviceSubdir = DetectedDeviceModel;
    }

    [RelayCommand]
    private void OpenDestinationFolder()
    {
        string target = Directory.Exists(FullDestinationPreview) ? FullDestinationPreview : DestinationPath;
        services.ShellLauncher.OpenFolder(target);
    }

    public void SetDetectedDevice(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        string sanitized = LibraryStorageService.SanitizeDeviceFolderName(model);
        DetectedDeviceModel = sanitized;

        if (!archiveFolderLocked)
        {
            DeviceSubdir = sanitized;
        }
    }

    [ObservableProperty]
    private string selectedScheme = "month (YYYY-MM)";

    // FTP Connection Properties
    [ObservableProperty]
    private string androidFtpHost = "192.168.1.100";

    [ObservableProperty]
    private int androidFtpPort = 2121;

    [ObservableProperty]
    private string androidFtpUser = "anonymous";

    [ObservableProperty]
    private string androidFtpPassword = string.Empty;

    [ObservableProperty]
    private string androidDeviceId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private string connectionStatusText = "未测试连接";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private bool isConnectionOk;

    [ObservableProperty]
    private bool isTestingConnection;

    /// <summary>设备标识区域的状态 / 指引文案（为空则不显示该行）。</summary>
    [ObservableProperty]
    private string deviceIdentityStatusText = string.Empty;

    /// <summary>设备标识状态是否为警示（识别失败 / 需人工核对）而非成功。</summary>
    [ObservableProperty]
    private bool isDeviceIdentityWarning;

    private bool deviceIdConfirmed;
    private bool suppressDeviceIdStatus;

    // Filter and Scope Properties
    [ObservableProperty]
    private bool ignoreSmallImages = true;

    partial void OnIgnoreSmallImagesChanged(bool value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private int minFileSizeKb = 100;

    partial void OnMinFileSizeKbChanged(int value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private bool includePhotos = true;

    partial void OnIncludePhotosChanged(bool value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private bool includeVideos = true;

    partial void OnIncludeVideosChanged(bool value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private DateTime? scopeDateFrom;

    partial void OnScopeDateFromChanged(DateTime? value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private DateTime? scopeDateTo;

    partial void OnScopeDateToChanged(DateTime? value) => UpdateScopeSummarySentence();

    [ObservableProperty]
    private AndroidBackupScopeMode scopeMode = AndroidBackupScopeMode.Default;

    private bool suppressCheckChanged;

    public bool IsScopeDefault
    {
        get => ScopeMode == AndroidBackupScopeMode.Default;
        set
        {
            if (value && ScopeMode != AndroidBackupScopeMode.Default)
            {
                ScopeMode = AndroidBackupScopeMode.Default;
                ApplyScopeMode(ScopeMode);
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeAll
    {
        get => ScopeMode == AndroidBackupScopeMode.All;
        set
        {
            if (value && ScopeMode != AndroidBackupScopeMode.All)
            {
                ScopeMode = AndroidBackupScopeMode.All;
                ApplyScopeMode(ScopeMode);
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeDateRange
    {
        get => ScopeMode == AndroidBackupScopeMode.DateRange;
        set
        {
            if (value && ScopeMode != AndroidBackupScopeMode.DateRange)
            {
                ScopeMode = AndroidBackupScopeMode.DateRange;
                ApplyScopeMode(ScopeMode);
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeAdvanced
    {
        get => ScopeMode == AndroidBackupScopeMode.Advanced;
        set
        {
            if (value && ScopeMode != AndroidBackupScopeMode.Advanced)
            {
                ScopeMode = AndroidBackupScopeMode.Advanced;
                ApplyScopeMode(ScopeMode);
                NotifyScopeProperties();
            }
        }
    }

    private void NotifyScopeProperties()
    {
        OnPropertyChanged(nameof(IsScopeDefault));
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeDateRange));
        OnPropertyChanged(nameof(IsScopeAdvanced));
    }

    [ObservableProperty]
    private string scopeSummarySentence = string.Empty;

    public string HeroPillText
    {
        get
        {
            if (IsTransferring)
            {
                return services.Localizer.Format("FmtBackupRunning", "备份中 ({0:F0}%)", ProgressPercentage);
            }

            if (CopiedCount > 0 || SkippedCount > 0 || FailedCount > 0)
            {
                return FailedCount > 0
                    ? services.Localizer.Format("FmtBackupDoneFailed", "完成 ({0}传输, {1}失败)", CopiedCount, FailedCount)
                    : services.Localizer.Format("FmtBackupDoneSkipped", "完成 ({0}传输, {1}跳过)", CopiedCount, SkippedCount);
            }

            string model = DetectedDeviceModel;
            return IsConnectionOk
                ? string.IsNullOrWhiteSpace(model)
                    ? services.Localizer.GetString("AndroidPillConnected", "已连接")
                    : services.Localizer.Format("FmtAndroidPillConnected", "已连接 {0}", model)
                : services.Localizer.GetString("AndroidPillNotConnected", "未连接或参数错误");
        }
    }

    private void HandleAlbumCheckChanged()
    {
        if (suppressCheckChanged)
        {
            return;
        }

        if (ScopeMode != AndroidBackupScopeMode.Advanced)
        {
            ScopeMode = AndroidBackupScopeMode.Advanced;
            NotifyScopeProperties();
        }

        UpdateScopeSummarySentence();
    }

    private void ApplyScopeMode(AndroidBackupScopeMode mode)
    {
        var states = Albums
            .Select(a => new AndroidAlbumState(a.RemotePath, a.DisplayName, a.IsChecked, a.IsCustom, a.ListedFileCount, a.ListedBytes))
            .ToList();
        IReadOnlyList<bool> nextStates = AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(ToSelectionMode(mode), states);

        suppressCheckChanged = true;
        try
        {
            for (int i = 0; i < Albums.Count && i < nextStates.Count; i++)
            {
                Albums[i].SetIsCheckedSilently(nextStates[i]);
            }
        }
        finally
        {
            suppressCheckChanged = false;
        }

        UpdateScopeSummarySentence();
    }

    public void UpdateScopeSummarySentence()
    {
        var input = new AndroidBackupScopeSummaryInput(
            Albums.Select(a => new AndroidAlbumState(a.RemotePath, a.DisplayName, a.IsChecked, a.IsCustom, a.ListedFileCount, a.ListedBytes)).ToList(),
            IsScopeDateRange,
            ScopeDateFrom,
            ScopeDateTo,
            IncludePhotos,
            IncludeVideos,
            IgnoreSmallImages,
            MinFileSizeKb);

        ScopeSummarySentence = AndroidBackupScopePlanner.BuildScopeSummary(input, services.Localizer);
    }

    public string ScopeDateFromText
    {
        get => ScopeDateFrom?.ToString("yyyy-MM-dd") ?? string.Empty;
        set
        {
            if (DateTime.TryParse(value, out DateTime dt))
            {
                ScopeDateFrom = dt;
            }
            else if (string.IsNullOrWhiteSpace(value))
            {
                ScopeDateFrom = null;
            }

            OnPropertyChanged(nameof(ScopeDateFromText));
        }
    }

    public string ScopeDateToText
    {
        get => ScopeDateTo?.ToString("yyyy-MM-dd") ?? string.Empty;
        set
        {
            if (DateTime.TryParse(value, out DateTime dt))
            {
                ScopeDateTo = dt;
            }
            else if (string.IsNullOrWhiteSpace(value))
            {
                ScopeDateTo = null;
            }

            OnPropertyChanged(nameof(ScopeDateToText));
        }
    }

    public Action? OpenManualModalAction { get; set; }

    [RelayCommand]
    private void OpenManualModal() => OpenManualModalAction?.Invoke();

    [ObservableProperty]
    private bool isAdvancedPanelOpen;

    [ObservableProperty]
    private bool isScanningAlbums;

    [ObservableProperty]
    private string scanStatusText = string.Empty;

    [ObservableProperty]
    private string customAlbumPath = string.Empty;

    public ObservableCollection<AndroidAlbumOptionViewModel> Albums { get; } = new();

    // Progress & Execution Properties
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private bool isTransferring;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private double progressPercentage;

    [ObservableProperty]
    private string currentFileName = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferringSubtitle))]
    private string speedText = "0.0 MB/s";

    [ObservableProperty]
    private int plannedItemCount;

    public double SpeedBytesPerSecond { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private int copiedCount;

    [ObservableProperty]
    private int remainingFilesCount;

    [ObservableProperty]
    private int totalFilesCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private int skippedCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroPillText))]
    private int failedCount;

    [ObservableProperty]
    private string transferredSizeText = "0 B / 0 B";

    [ObservableProperty]
    private string etaText = "--";

    [ObservableProperty]
    private string progressText = App.GetString("MsgReady", "准备就绪");

    private readonly StickyText progressSticky = new();
    private string? fileStatusKey;
    private string? etaKey;
    private TimeSpan? etaSpan;

    // Modal Details Properties
    [ObservableProperty]
    private bool isDetailModalOpen;

    [ObservableProperty]
    private string detailModalTitle = string.Empty;

    [ObservableProperty]
    private ObservableCollection<TransferItemDetail> detailItems = new();

    private readonly List<TransferItemDetail> copiedDetails = new();
    private readonly List<TransferItemDetail> skippedDetails = new();
    private readonly List<TransferItemDetail> failedDetails = new();

    public ObservableCollection<string> OrganizeSchemes { get; } = new()
    {
        "month (YYYY-MM)",
        "year-month (YYYY\\YYYY-MM)",
        "year (YYYY)",
        "flat",
    };

    public ObservableCollection<string> LogEntries { get; } = new()
    {
        "[INFO] PicHarbor Android 备份引擎就绪。",
        "[INFO] 请填写手机 FTP 连接参数，选择相册后点击“开始增量备份”。",
    };

    public AndroidBackupViewModel() : this(null, AndroidBackupServices.CreateWpfDefault()) { }

    public AndroidBackupViewModel(Action<string>? onPathChangedCallback)
        : this(onPathChangedCallback, AndroidBackupServices.CreateWpfDefault()) { }

    public AndroidBackupViewModel(Action<string>? onPathChangedCallback, AndroidBackupServices services)
    {
        this.onPathChangedCallback = onPathChangedCallback;
        this.services = services ?? throw new ArgumentNullException(nameof(services));

        // Initialized before LoadConfig so startup config properties trigger the 800ms debounced auto-connection probe.
        autoConnDebouncer = new DebouncedAction(
            TimeSpan.FromMilliseconds(800),
            OnAutoConnectionDebounceElapsed,
            services.TimeProvider,
            services.Dispatcher);

        LoadConfig();
        InitDefaultAlbums();
    }

    public void Dispose()
    {
        autoConnDebouncer.Dispose();
        backupCts?.Dispose();
    }

    private void InitDefaultAlbums()
    {
        Albums.Clear();
        foreach (AndroidAlbumPreset preset in AndroidBackupScopePlanner.DefaultPresets)
        {
            Albums.Add(new AndroidAlbumOptionViewModel
            {
                DisplayName = services.Localizer.GetString(preset.NameKey, preset.NameFallback),
                RemotePath = preset.RemotePath,
                DetailText = services.Localizer.GetString(preset.DetailKey, preset.DetailFallback),
                IsChecked = preset.DefaultChecked,
                IsCustom = false,
                OnCheckChanged = HandleAlbumCheckChanged,
            });
        }

        UpdateScopeSummarySentence();
    }

    private void RefreshAlbumLabels()
    {
        foreach (AndroidAlbumOptionViewModel album in Albums)
        {
            if (AndroidBackupScopePlanner.LocalizeAlbumName(album.RemotePath, services.Localizer) is string name)
            {
                album.DisplayName = name;
            }

            if (album.ListedFileCount >= 0)
            {
                album.DetailText = services.Localizer.Format("FmtAlbumCount", "{0:N0} 项 · {1}", album.ListedFileCount, ByteSize.Humanize(album.ListedBytes));
            }
            else if (album.IsCustom)
            {
                album.DetailText = services.Localizer.GetString("AlbumCustomDetail", "自定义添加目录");
            }
            else if (AndroidBackupScopePlanner.LocalizeAlbumDetail(album.RemotePath, services.Localizer) is string detail)
            {
                album.DetailText = detail;
            }
        }
    }

    private string connectionKey = "AndroidConnUntested";
    private string connectionFallback = "未测试连接";
    private object[] connectionArgs = [];
    private string scanKey = string.Empty;
    private string scanFallback = string.Empty;
    private object[] scanArgs = [];

    private void SetConnection(string key, string fallback, params object[] args)
    {
        connectionKey = key;
        connectionFallback = fallback;
        connectionArgs = args;
        ApplyConnectionStatus();
    }

    private void ApplyConnectionStatus()
    {
        ConnectionStatusText = services.Localizer.Format(connectionKey, connectionFallback, connectionArgs);
    }

    private void SetFileStatus(string key, string fallback)
    {
        fileStatusKey = key;
        CurrentFileName = services.Localizer.GetString(key, fallback);
    }

    private void ApplyFileStatus()
    {
        if (fileStatusKey is not null)
        {
            CurrentFileName = services.Localizer.GetString(fileStatusKey, string.Empty);
        }
    }

    private void SetEtaKey(string key, string fallback)
    {
        etaKey = key;
        etaSpan = null;
        EtaText = services.Localizer.GetString(key, fallback);
    }

    private void SetEtaSpan(TimeSpan span)
    {
        etaKey = null;
        etaSpan = span;
        EtaText = UiText.Duration(span);
    }

    private void ApplyEta()
    {
        if (etaKey is not null)
        {
            EtaText = services.Localizer.GetString(etaKey, string.Empty);
        }
        else if (etaSpan is TimeSpan span)
        {
            EtaText = UiText.Duration(span);
        }
    }

    private void SetScan(string key, string fallback, params object[] args)
    {
        scanKey = key;
        scanFallback = fallback;
        scanArgs = args;
        ApplyScanStatus();
    }

    private void ApplyScanStatus()
    {
        if (string.IsNullOrEmpty(scanKey))
        {
            return;
        }

        ScanStatusText = services.Localizer.Format(scanKey, scanFallback, scanArgs);
    }

    private void LoadConfig()
    {
        AndroidBackupConfigSnapshot config = services.ConfigStore.Load();
        suppressDeviceIdStatus = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(config.DestinationPath))
            {
                DestinationPath = config.DestinationPath;
            }

            if (!string.IsNullOrWhiteSpace(config.SelectedScheme))
            {
                SelectedScheme = config.SelectedScheme;
            }

            AndroidFtpHost = config.FtpHost;
            AndroidFtpPort = config.FtpPort;
            AndroidFtpUser = config.FtpUser;
            AndroidFtpPassword = config.FtpPassword;

            if (!string.IsNullOrWhiteSpace(config.DeviceName))
            {
                DetectedDeviceModel = config.DeviceName;
            }

            AndroidDeviceId = config.DeviceId;
            deviceIdConfirmed = config.DeviceIdConfirmed;
            MinFileSizeKb = config.MinFileSizeKb;
            IgnoreSmallImages = config.IgnoreSmallImages;
            IncludePhotos = config.IncludePhotos;
            IncludeVideos = config.IncludeVideos;
        }
        finally
        {
            suppressDeviceIdStatus = false;
        }
    }

    public void SaveConfig()
    {
        services.ConfigStore.Save(new AndroidBackupConfigSnapshot
        {
            DestinationPath = DestinationPath,
            SelectedScheme = SelectedScheme,
            FtpHost = AndroidFtpHost,
            FtpPort = AndroidFtpPort,
            FtpUser = AndroidFtpUser,
            FtpPassword = AndroidFtpPassword,
            DeviceName = DetectedDeviceModel,
            DeviceId = AndroidDeviceId,
            DeviceIdConfirmed = deviceIdConfirmed,
            MinFileSizeKb = MinFileSizeKb,
            IgnoreSmallImages = IgnoreSmallImages,
            IncludePhotos = IncludePhotos,
            IncludeVideos = IncludeVideos,
        });
    }

    [RelayCommand]
    private void BrowseDestination()
    {
        string initialDir = Directory.Exists(DestinationPath)
            ? DestinationPath
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        string? selected = services.DialogService.PickDestinationFolder(
            services.Localizer.GetString("AndroidBrowseTitle", "选择备份归档目标目录"),
            initialDir);

        if (!string.IsNullOrWhiteSpace(selected))
        {
            DestinationPath = selected;
            onPathChangedCallback?.Invoke(DestinationPath);
            SaveConfig();
        }
    }

    private void ScheduleAutoConnectionTest() => autoConnDebouncer.Trigger();

    private void OnAutoConnectionDebounceElapsed()
    {
        if (IsTransferring || IsTestingConnection)
        {
            return;
        }

        TestConnectionCommand.Execute(null);
    }

    partial void OnAndroidFtpHostChanged(string value) => ScheduleAutoConnectionTest();

    partial void OnAndroidFtpPortChanged(int value) => ScheduleAutoConnectionTest();

    partial void OnAndroidFtpUserChanged(string value) => ScheduleAutoConnectionTest();

    partial void OnAndroidFtpPasswordChanged(string value) => ScheduleAutoConnectionTest();

    /// <summary>
    /// 读取手机端已有的唯一码并填入「设备标识」。
    /// </summary>
    public async Task ReadDeviceIdentityAsync(bool silent = false)
    {
        if (IsTransferring || string.IsNullOrWhiteSpace(AndroidFtpHost))
        {
            return;
        }

        if (!silent)
        {
            SetDeviceIdentityStatus("AndroidIdReading", "正在读取手机端标识...", isWarning: false);
        }

        AndroidIdentityReadResult result = await services.IdentityCoordinator
            .ReadDeviceIdentityAsync(BuildEndpoint(), AndroidDeviceId, DestinationPath, silent)
            .ConfigureAwait(true);

        if (result.AdoptedNewId && !string.IsNullOrWhiteSpace(result.AdoptedDeviceId))
        {
            AndroidDeviceId = result.AdoptedDeviceId;
            deviceIdConfirmed = true;
            SaveConfig();
        }

        if (!string.IsNullOrWhiteSpace(result.ResolvedDisplayName))
        {
            DetectedDeviceModel = result.ResolvedDisplayName;
            SaveConfig();
        }

        if (result.Status is not null)
        {
            ApplyIdentityStatus(result.Status);
        }
    }

    [RelayCommand]
    private async Task GenerateAndBindDeviceIdAsync()
    {
        AndroidFtpEndpoint ep = BuildEndpoint();
        var dialog = new AndroidPairingDialog(
            archiveRoot: DestinationPath,
            deviceModel: string.IsNullOrWhiteSpace(DetectedDeviceModel) ? "Android" : DetectedDeviceModel,
            ftpHost: ep.Host,
            ftpPort: ep.Port,
            ftpUser: ep.User,
            ftpPassword: ep.Password,
            legacyUdid: string.IsNullOrWhiteSpace(AndroidDeviceId) ? null : $"android:{AndroidDeviceId.Trim()}",
            legacyPhCode: DeviceCodeIdentity.IsLegacyPhCode(AndroidDeviceId) ? AndroidDeviceId.Trim() : null,
            allowTemporary: false)
        {
            Owner = Application.Current?.MainWindow
        };

        dialog.ShowDialog();

        if (!string.IsNullOrWhiteSpace(dialog.BoundDeviceCode))
        {
            AndroidDeviceId = dialog.BoundDeviceCode;
            deviceIdConfirmed = true;
            SaveConfig();
            AddLog($"[INFO] Android 设备已绑定 6 位设备码：{dialog.BoundDeviceCode}");
            SetDeviceIdentityStatus("FmtAndroidIdSuccess", "已绑定设备标识：{0}", isWarning: false, dialog.BoundDeviceCode);
        }

        await Task.CompletedTask;
    }

    partial void OnAndroidDeviceIdChanged(string value)
    {
        if (suppressDeviceIdStatus || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        deviceIdConfirmed = true;
        SaveConfig();
        SetDeviceIdentityStatus("AndroidIdManualAccepted", "已使用手动填写的设备标识。", isWarning: false);
    }

    /// <summary>当前设备在归档库中的 udid。</summary>
    public string CurrentDeviceUid => AndroidBackupScopePlanner.BuildDeviceUid(AndroidDeviceId, AndroidFtpHost);

    private void ApplyIdentityStatus(AndroidIdentityStatus status) =>
        SetDeviceIdentityStatus(status.ResourceKey, status.Fallback, status.IsWarning, status.Args);

    private void SetDeviceIdentityStatus(string key, string fallback, bool isWarning, params object[] args)
    {
        IsDeviceIdentityWarning = isWarning;
        DeviceIdentityStatusText = services.Localizer.Format(key, fallback, args);
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        IsTestingConnection = true;
        SetConnection("AndroidConnTesting", "正在连接 FTP 服务器...");
        AddLog($"[INFO] 正在测试连接到 {AndroidFtpHost}:{AndroidFtpPort}...");

        try
        {
            AndroidConnectionTestResult result = await services.Orchestrator
                .TestConnectionAsync(BuildEndpoint())
                .ConfigureAwait(false);

            await services.Dispatcher.InvokeAsync(() =>
            {
                if (result.Succeeded)
                {
                    IsConnectionOk = true;
                    SetConnection("FmtAndroidConnOk", "✅ 连接成功 ({0}:{1})", AndroidFtpHost, AndroidFtpPort);
                    AddLog("[SUCCESS] 成功连接至 Android FTP 服务器。");
                    SaveConfig();
                }
                else
                {
                    IsConnectionOk = false;
                    SetConnection("FmtAndroidConnFail", "❌ 连接失败: {0}", result.ErrorMessage ?? string.Empty);
                    AddLog($"[ERROR] 连接失败: {result.ErrorMessage}");
                }
            }).ConfigureAwait(true);

            if (result.Succeeded)
            {
                await ReadDeviceIdentityAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            IsTestingConnection = false;
        }
    }

    [RelayCommand]
    private async Task ScanAlbumsAsync()
    {
        IsScanningAlbums = true;
        SetScan("AndroidScanRunning", "正在扫描手机相册并进行智能过滤...");
        AddLog("[INFO] 开始深度扫描手机公共相册目录 (DCIM, Pictures, Download, Movies)...");

        try
        {
            AndroidAlbumScanResult result = await services.Orchestrator
                .ScanAlbumsAsync(BuildEndpoint(), BuildFilterOptions())
                .ConfigureAwait(false);

            await services.Dispatcher.InvokeAsync(() =>
            {
                if (result.Succeeded)
                {
                    var checkedPaths = Albums
                        .Where(a => a.IsChecked)
                        .Select(a => a.RemotePath)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    IReadOnlyList<AndroidScannedAlbumPlan> merged = AndroidBackupScopePlanner
                        .MergeScannedAlbums(result.DiscoveredAlbums, checkedPaths, services.Localizer);

                    suppressCheckChanged = true;
                    try
                    {
                        Albums.Clear();
                        foreach (AndroidScannedAlbumPlan item in merged)
                        {
                            Albums.Add(new AndroidAlbumOptionViewModel
                            {
                                DisplayName = item.DisplayName,
                                RemotePath = item.RemotePath,
                                ListedFileCount = item.ListedFileCount,
                                ListedBytes = item.ListedBytes,
                                DetailText = services.Localizer.Format("FmtAlbumCount", "{0:N0} 项 · {1}", item.ListedFileCount, ByteSize.Humanize(item.ListedBytes)),
                                IsChecked = item.IsChecked,
                                IsCustom = false,
                                OnCheckChanged = HandleAlbumCheckChanged,
                            });
                        }
                    }
                    finally
                    {
                        suppressCheckChanged = false;
                    }

                    SetScan("FmtAndroidScanDone", "✅ 扫描完成：识别出 {0} 个有效相册 (纯小图/缓存目录已自动排除)", Albums.Count);
                    AddLog($"[SUCCESS] 识别到 {Albums.Count} 个有效相册。");
                    UpdateScopeSummarySentence();
                }
                else
                {
                    SetScan("FmtAndroidScanFail", "❌ 扫描失败: {0}", result.ErrorMessage ?? string.Empty);
                    AddLog($"[ERROR] 相册扫描出错: {result.ErrorMessage}");
                }
            }).ConfigureAwait(true);
        }
        finally
        {
            IsScanningAlbums = false;
        }
    }

    [RelayCommand]
    private void SelectAllAlbums()
    {
        suppressCheckChanged = true;
        try
        {
            foreach (AndroidAlbumOptionViewModel a in Albums)
            {
                a.SetIsCheckedSilently(true);
            }
        }
        finally
        {
            suppressCheckChanged = false;
        }

        if (ScopeMode != AndroidBackupScopeMode.All && ScopeMode != AndroidBackupScopeMode.Advanced)
        {
            ScopeMode = AndroidBackupScopeMode.All;
            NotifyScopeProperties();
        }

        UpdateScopeSummarySentence();
    }

    [RelayCommand]
    private void DeselectAllAlbums()
    {
        suppressCheckChanged = true;
        try
        {
            foreach (AndroidAlbumOptionViewModel a in Albums)
            {
                a.SetIsCheckedSilently(false);
            }
        }
        finally
        {
            suppressCheckChanged = false;
        }

        if (ScopeMode != AndroidBackupScopeMode.Advanced)
        {
            ScopeMode = AndroidBackupScopeMode.Advanced;
            NotifyScopeProperties();
        }

        UpdateScopeSummarySentence();
    }

    [RelayCommand]
    private void AddCustomAlbum()
    {
        if (!AndroidBackupScopePlanner.TryNormalizeCustomAlbumPath(
                CustomAlbumPath,
                Albums.Select(a => a.RemotePath),
                out string path,
                out string displayName))
        {
            return;
        }

        Albums.Add(new AndroidAlbumOptionViewModel
        {
            DisplayName = displayName,
            RemotePath = path,
            DetailText = services.Localizer.GetString("AlbumCustomDetail", "自定义添加目录"),
            IsChecked = true,
            IsCustom = true,
            OnCheckChanged = HandleAlbumCheckChanged,
        });

        CustomAlbumPath = string.Empty;
        AddLog($"[INFO] 已添加自定义相册目录: {path}");
        if (ScopeMode != AndroidBackupScopeMode.Advanced)
        {
            ScopeMode = AndroidBackupScopeMode.Advanced;
            NotifyScopeProperties();
        }

        UpdateScopeSummarySentence();
    }

    [RelayCommand]
    private void RemoveAlbum(AndroidAlbumOptionViewModel album)
    {
        if (album is not null)
        {
            Albums.Remove(album);
            UpdateScopeSummarySentence();
        }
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
    }

    [RelayCommand]
    private void ShowCopiedDetails()
    {
        DetailModalTitle = services.Localizer.GetString("AndroidDetailCopied", "🤖 Android 备份 已传输文件明细 (Copied)");
        DetailItems = new ObservableCollection<TransferItemDetail>(copiedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowSkippedDetails()
    {
        DetailModalTitle = services.Localizer.GetString("AndroidDetailSkipped", "🤖 Android 备份 已跳过文件明细 (Skipped - 增量已存在)");
        DetailItems = new ObservableCollection<TransferItemDetail>(skippedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowFailedDetails()
    {
        DetailModalTitle = services.Localizer.GetString("AndroidDetailFailed", "⚠️ Android 备份 失败文件明细 (Failed)");
        DetailItems = new ObservableCollection<TransferItemDetail>(failedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void CloseDetailModal() => IsDetailModalOpen = false;

    [RelayCommand]
    private void CancelBackup()
    {
        if (backupCts is not null && !backupCts.IsCancellationRequested)
        {
            AddLog("[WARN] 用户请求取消备份操作...");
            backupCts.Cancel();
        }
    }

    private async Task<bool> EnsureArchiveFolderAsync()
    {
        AndroidArchiveFolderResolution resolution = await services.ArchiveFolderResolver
            .EnsureArchiveFolderAsync(DestinationPath, CurrentDeviceUid, DeviceSubdir, DetectedDeviceModel, archiveFolderLocked)
            .ConfigureAwait(true);

        if (!resolution.Confirmed)
        {
            return false;
        }

        DeviceSubdir = resolution.FolderName;
        archiveFolderLocked = true;
        if (resolution.WasNewlyPrompted)
        {
            SaveConfig();
        }

        if (!string.IsNullOrWhiteSpace(resolution.InfoLogMessage))
        {
            AddLog(resolution.InfoLogMessage);
        }

        return true;
    }

    [RelayCommand]
    private async Task StartBackupAsync()
    {
        if (services.UpdateWorkGate.IsInstalling || IsTransferring)
        {
            return;
        }

        var selectedAlbums = Albums.Where(a => a.IsChecked).Select(a => a.RemotePath).ToList();
        if (selectedAlbums.Count == 0)
        {
            services.DialogService.ShowWarning(
                services.Localizer.GetString("AndroidPickAlbumWarning", "请至少勾选一个要备份的相册文件夹。"),
                services.Localizer.GetString("MsgBoxTitle", "提示"));
            return;
        }

        SaveConfig();

        string effectiveDeviceId = AndroidDeviceId;
        if (!string.IsNullOrWhiteSpace(DestinationPath) && Directory.Exists(DestinationPath))
        {
            string modelForVerify = string.IsNullOrWhiteSpace(DetectedDeviceModel) ? "Android" : DetectedDeviceModel;
            string? udidHint = string.IsNullOrWhiteSpace(AndroidDeviceId) ? null : $"android:{AndroidDeviceId.Trim()}";
            DeviceVerifyResult verify = DeviceIdentityService.VerifyIdentity(
                DestinationPath,
                "android",
                modelForVerify,
                null,
                AndroidDeviceId,
                udidHint);

            if (verify.State != DeviceVerifyState.Matched)
            {
                AndroidFtpEndpoint ep = BuildEndpoint();
                var gateDialog = new AndroidPairingDialog(
                    archiveRoot: DestinationPath,
                    deviceModel: modelForVerify,
                    ftpHost: ep.Host,
                    ftpPort: ep.Port,
                    ftpUser: ep.User,
                    ftpPassword: ep.Password,
                    legacyUdid: verify.MatchedDevice?.Udid ?? udidHint,
                    legacyPhCode: verify.LegacyPhCode ?? (DeviceCodeIdentity.IsLegacyPhCode(AndroidDeviceId) ? AndroidDeviceId.Trim() : null),
                    allowTemporary: true)
                {
                    Owner = Application.Current?.MainWindow
                };

                gateDialog.ShowDialog();
                if (!string.IsNullOrWhiteSpace(gateDialog.BoundDeviceCode))
                {
                    AndroidDeviceId = gateDialog.BoundDeviceCode;
                    effectiveDeviceId = gateDialog.BoundDeviceCode;
                    deviceIdConfirmed = true;
                    SaveConfig();
                }
                else if (gateDialog.UsedTemporaryDevice && !string.IsNullOrWhiteSpace(gateDialog.BoundUdid))
                {
                    effectiveDeviceId = gateDialog.BoundUdid;
                }
                else
                {
                    return;
                }
            }
        }

        if (!await EnsureArchiveFolderAsync().ConfigureAwait(true))
        {
            return;
        }

        IsTransferring = true;
        backupCts?.Dispose();
        backupCts = new CancellationTokenSource();
        CancellationToken ct = backupCts.Token;

        copiedDetails.Clear();
        skippedDetails.Clear();
        failedDetails.Clear();
        CopiedCount = 0;
        RemainingFilesCount = 0;
        TotalFilesCount = 0;
        PlannedItemCount = 0;
        SpeedBytesPerSecond = 0;
        SkippedCount = 0;
        FailedCount = 0;
        ProgressPercentage = 0;
        SetFileStatus("StatusScanning", "正在扫描文件...");
        ProgressText = progressSticky.Set("AndroidBackupInit", "正在扫描 Android 设备上的媒体文件...");
        SpeedText = "0.0 MB/s";
        EtaText = "--";

        var request = new AndroidBackupRequest(
            BuildEndpoint(),
            effectiveDeviceId,
            DetectedDeviceModel,
            DestinationPath,
            DeviceSubdir,
            SelectedScheme,
            selectedAlbums,
            BuildFilterOptions(),
            IsScopeDateRange ? ScopeDateFrom : null,
            IsScopeDateRange ? ScopeDateTo : null);

        var sink = new BackupSink(this);

        try
        {
            AndroidBackupOutcome outcome = await Task
                .Run(() => services.Orchestrator.RunBackupAsync(request, PauseGate, sink, ct), ct)
                .ConfigureAwait(false);

            await services.Dispatcher.InvokeAsync(() => ApplyBackupOutcome(outcome)).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            await services.Dispatcher.InvokeAsync(() =>
                ApplyBackupOutcome(new AndroidBackupOutcome(AndroidBackupOutcomeKind.Cancelled))).ConfigureAwait(true);
        }
        finally
        {
            await services.Dispatcher.InvokeAsync(() => IsTransferring = false).ConfigureAwait(true);
        }
    }

    private void ApplyBackupOutcome(AndroidBackupOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case AndroidBackupOutcomeKind.Completed:
                ProgressPercentage = 100;
                ProgressText = progressSticky.Set(
                    "FmtAndroidBackupDone",
                    "🎉 增量备份完成: {0} 已传输, {1} 增量跳过, {2} 失败",
                    outcome.CopiedCount,
                    outcome.SkippedCount,
                    outcome.FailedCount);
                SetFileStatus("AndroidEtaDone", "已完成");
                SpeedText = "0.0 MB/s";
                SetEtaKey("AndroidEtaDone", "已完成");
                break;

            case AndroidBackupOutcomeKind.Empty:
                ProgressText = progressSticky.Set("AndroidBackupNone", "未发现需要备份的媒体文件。");
                SetFileStatus("StatusDoneShort", "完成");
                break;

            case AndroidBackupOutcomeKind.Cancelled:
                ProgressText = progressSticky.Set("AndroidBackupCancelled", "⚠️ 备份已由用户取消。");
                SetFileStatus("StatusCancelledShort", "已取消");
                break;

            case AndroidBackupOutcomeKind.Failed:
                ProgressText = progressSticky.Set("FmtAndroidBackupError", "❌ 备份出错: {0}", outcome.ErrorMessage ?? string.Empty);
                SetFileStatus("StatusAborted", "异常中断");
                break;
        }
    }

    private void UpdateSnapshotUI(ProgressSnapshot snapshot)
    {
        services.Dispatcher.Post(() =>
        {
            ProgressPercentage = snapshot.ByteFraction * 100;
            CopiedCount = snapshot.CopiedFiles;
            SkippedCount = snapshot.SkippedFiles;
            FailedCount = snapshot.FailedFiles;
            RemainingFilesCount = Math.Max(0, snapshot.TotalFiles - snapshot.ProcessedFiles);
            TotalFilesCount = snapshot.TotalFiles;
            TransferredSizeText = $"{ByteSize.Humanize(snapshot.ProcessedBytes)} / {ByteSize.Humanize(snapshot.TotalBytes)}";

            if (snapshot.Eta.HasValue)
            {
                SetEtaSpan(snapshot.Eta.Value);
            }
            else if (snapshot.ByteFraction >= 1.0)
            {
                SetEtaKey("MsgBackupCompleted", "备份完成");
            }
            else
            {
                SetEtaKey("MsgCalculating", "计算中...");
            }

            int items = PlannedItemCount > 0 ? PlannedItemCount : snapshot.TotalFiles;
            ProgressText = progressSticky.Set(
                "FmtBackupProgressShort",
                "{0:F1}% · {1:N0} 张（文件 {2:N0}/{3:N0}）",
                snapshot.ByteFraction * 100,
                items,
                snapshot.ProcessedFiles,
                snapshot.TotalFiles);

            SpeedBytesPerSecond = snapshot.CurrentBytesPerSecond;
            double mbps = snapshot.CurrentBytesPerSecond / 1024d / 1024d;
            SpeedText = $"{mbps:F1} MB/s";
            if (string.IsNullOrWhiteSpace(snapshot.CurrentFileName))
            {
                SetFileStatus("StatusInProgress", "进行中...");
            }
            else
            {
                fileStatusKey = null;
                CurrentFileName = snapshot.CurrentFileName;
            }
        });
    }

    private void AddLog(string line)
    {
        string entry = $"[{services.TimeProvider.GetLocalNow():HH:mm:ss}] {line}";
        services.Dispatcher.Post(() =>
        {
            LogEntries.Add(entry);
            if (LogEntries.Count > 1000)
            {
                LogEntries.RemoveAt(0);
            }
        });
    }

    private AndroidFtpEndpoint BuildEndpoint() =>
        new(AndroidFtpHost, AndroidFtpPort, AndroidFtpUser, AndroidFtpPassword);

    private AndroidBackupFilterOptions BuildFilterOptions() =>
        new()
        {
            MinFileSizeBytes = MinFileSizeKb * 1024L,
            IgnoreSmallImages = IgnoreSmallImages,
            IncludePhotos = IncludePhotos,
            IncludeVideos = IncludeVideos,
        };

    private static AndroidBackupScopeSelectionMode ToSelectionMode(AndroidBackupScopeMode mode) => mode switch
    {
        AndroidBackupScopeMode.Default => AndroidBackupScopeSelectionMode.Default,
        AndroidBackupScopeMode.All => AndroidBackupScopeSelectionMode.All,
        AndroidBackupScopeMode.DateRange => AndroidBackupScopeSelectionMode.DateRange,
        AndroidBackupScopeMode.Advanced => AndroidBackupScopeSelectionMode.Advanced,
        _ => AndroidBackupScopeSelectionMode.Default,
    };

    private sealed class BackupSink(AndroidBackupViewModel vm) : IAndroidBackupSink
    {
        public void OnLog(string message) => vm.AddLog(message);

        public void OnPlanned(int itemCount, int fileCount, long totalBytes)
        {
            vm.services.Dispatcher.Post(() => vm.PlannedItemCount = itemCount);
        }

        public void OnProgress(ProgressSnapshot snapshot) => vm.UpdateSnapshotUI(snapshot);

        public void OnFileCompleted(AndroidTransferItemRecord record, int copiedCount, int skippedCount, int failedCount)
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
                switch (record.Status)
                {
                    case CopyStatus.Copied:
                        vm.copiedDetails.Add(detailItem);
                        break;
                    case CopyStatus.Skipped:
                        vm.skippedDetails.Add(detailItem);
                        break;
                    case CopyStatus.Failed:
                        vm.failedDetails.Add(detailItem);
                        break;
                }

                vm.CopiedCount = copiedCount;
                vm.SkippedCount = skippedCount;
                vm.FailedCount = failedCount;
            });
        }
    }
}
