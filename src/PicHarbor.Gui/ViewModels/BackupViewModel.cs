using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.Core.Device;
using PicHarbor.Core.Errors;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Preflight;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Summary;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public partial class BackupViewModel : ObservableObject
{
    private readonly Action<string>? onPathChangedCallback;
    private CancellationTokenSource? backupCts;
    public PicHarbor.Core.Transfer.TransferPauseGate PauseGate { get; } = new();

    public Action? NavigateToSettingsAction { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullDestinationPreview))]
    [NotifyPropertyChangedFor(nameof(TargetDriveSummary))]
    [NotifyPropertyChangedFor(nameof(TargetDriveFreeSpaceText))]
    [NotifyPropertyChangedFor(nameof(TargetDriveSubtext))]
    [NotifyPropertyChangedFor(nameof(DestinationSubtitle))]
    private string destinationPath = MainViewModel.DefaultArchivePath;

    [ObservableProperty]
    private string detectedDeviceModel = "iPhone";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullDestinationPreview))]
    [NotifyPropertyChangedFor(nameof(DestinationSubtitle))]
    private string deviceSubdir = string.Empty;

    public string FullDestinationPreview =>
        Path.Combine(DestinationPath, LibraryStorageService.SanitizeDeviceFolderName(DeviceSubdir));

    public string DestinationSubtitle =>
        string.Format(App.GetString("FmtTargetPath", "目标: {0}"), FullDestinationPreview);

    public string TransferringSubtitle =>
        string.Format(App.GetString("FmtTransferring", "正在传输 · {0}"), SpeedText);

    public string TargetDriveFreeSpaceText
    {
        get
        {
            string? root = Path.GetPathRoot(DestinationPath);
            if (string.IsNullOrEmpty(root)) return "--";
            try
            {
                var d = new DriveInfo(root);
                if (d.IsReady)
                {
                    double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                    if (freeGb >= 1024)
                    {
                        return string.Format(App.GetString("FmtDriveFreeTb", "{0:F2} TB 可用"), freeGb / 1024.0);
                    }
                    return string.Format(App.GetString("FmtDriveFreeGb", "{0:F1} GB 可用"), freeGb);
                }
            }
            catch { }
            return "--";
        }
    }

    public string TargetDriveSubtext
    {
        get
        {
            string? root = Path.GetPathRoot(DestinationPath);
            return string.IsNullOrEmpty(root)
                ? DestinationPath
                : string.Format(App.GetString("FmtDriveSubtext", "{0} 盘可用空间 ({1})"), root.TrimEnd('\\'), DestinationPath);
        }
    }

    public string TargetDriveSummary
    {
        get
        {
            string? root = Path.GetPathRoot(DestinationPath);
            if (string.IsNullOrEmpty(root)) return DestinationPath;
            try
            {
                var d = new DriveInfo(root);
                if (d.IsReady)
                {
                    double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                    return string.Format(App.GetString("FmtDriveSummary", "{0} ({1}) - 可用: {2:F1} GB"), root.TrimEnd('\\'), DestinationPath, freeGb);
                }
            }
            catch { }
            return DestinationPath;
        }
    }

    public void RefreshDriveSpace()
    {
        OnPropertyChanged(nameof(TargetDriveFreeSpaceText));
        OnPropertyChanged(nameof(TargetDriveSummary));
        OnPropertyChanged(nameof(TargetDriveSubtext));
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(DestinationSubtitle));
        OnPropertyChanged(nameof(TransferringSubtitle));
        RefreshDriveSpace();
        if (!IsTransferring && CopiedCount == 0 && SkippedCount == 0 && FailedCount == 0)
        {
            ProgressText = App.GetString("MsgReady", "准备就绪");
        }

        if (androidTestSticky.HasValue)
        {
            AndroidTestStatus = androidTestSticky.Current;
        }
    }

    [RelayCommand]
    private void NavigateToSettings() => NavigateToSettingsAction?.Invoke();

    [RelayCommand]
    private void ResetDeviceSubdir()
    {
        // 已锁定（首次备份已确定）时不允许再改，否则文件会散到两个目录。
        if (archiveFolderLocked) return;
        DeviceSubdir = DetectedDeviceModel;
    }

    [RelayCommand]
    private void OpenDestinationFolder()
    {
        string target = Directory.Exists(FullDestinationPreview) ? FullDestinationPreview : DestinationPath;
        if (!string.IsNullOrWhiteSpace(target))
        {
            try
            {
                if (!Directory.Exists(target)) Directory.CreateDirectory(target);
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch { }
        }
    }

    /// <summary>最近一次识别到的 iPhone UDID；用于按设备身份查归档库。</summary>
    public string DeviceUdid { get; private set; } = string.Empty;

    public void SetDetectedDevice(string model, string? udid = null)
    {
        if (!string.IsNullOrWhiteSpace(udid))
        {
            DeviceUdid = udid.Trim();
        }

        if (string.IsNullOrWhiteSpace(model)) return;
        string sanitized = LibraryStorageService.SanitizeDeviceFolderName(model);

        // 用户重命名过的显示名优先于设备自报的名字。
        if (!displayNameLocked)
        {
            DetectedDeviceModel = sanitized;
        }

        // 归档文件夹名一旦锁定就不再跟随显示名（已有文件在旧目录里）。
        if (!archiveFolderLocked)
        {
            DeviceSubdir = DetectedDeviceModel;
        }
    }

    /// <summary>用户通过「重命名」设定显示名；设定后不再被设备自报的名字覆盖。</summary>
    public void ApplyUserDisplayName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        DetectedDeviceModel = LibraryStorageService.SanitizeDeviceFolderName(name);
        displayNameLocked = true;
    }

    /// <summary>显示名是否已由用户设定（或从配置恢复）。</summary>
    private bool displayNameLocked;

    /// <summary>归档文件夹名是否已锁定（已写入配置）。</summary>
    private bool archiveFolderLocked;

    /// <summary>
    /// 确保归档文件夹名已确定。
    /// </summary>
    /// <remarks>
    /// 判据顺序：<b>先按设备身份（UDID）查归档库</b>（归档目录名与设备记录同生共死，是唯一权威），
    /// 库里没有才问用户。这样老归档不会因配置缺字段被重复询问，也不会把照片写进新目录。
    /// </remarks>
    private async Task<bool> EnsureArchiveFolderAsync()
    {
        if (archiveFolderLocked && !string.IsNullOrWhiteSpace(DeviceSubdir))
        {
            return true;
        }

        // iPhone 的身份键：优先 UDID；尚未识别到设备时回落显示名（与旧版本语义一致）。
        string uid = string.IsNullOrWhiteSpace(DeviceUdid) ? DetectedDeviceModel : DeviceUdid;
        bool archiveReady = !string.IsNullOrWhiteSpace(DestinationPath) && Directory.Exists(DestinationPath);
        bool hasUid = !string.IsNullOrWhiteSpace(uid);

        if (archiveReady && hasUid)
        {
            try
            {
                // ① 库里有明确记录 → 直接采用，不打扰用户。
                string? stored = await PicHarbor.Core.Search.ArchiveRepository
                    .GetDeviceArchiveFolderAsync(DestinationPath, uid)
                    .ConfigureAwait(true);

                if (!string.IsNullOrWhiteSpace(stored))
                {
                    DeviceSubdir = stored;
                    archiveFolderLocked = true;
                    AddLog($"[INFO] 归档文件夹沿用既有记录：{DeviceSubdir}");
                    return true;
                }

                // ② 已知设备、但库里没记归档目录名（升级上来的老记录）：
                //    旧版本用显示名当目录名，且目录确实存在 → 采用并回写库。
                string? storedName = await PicHarbor.Core.Search.ArchiveRepository
                    .GetDeviceNameAsync(DestinationPath, uid)
                    .ConfigureAwait(true);

                if (!string.IsNullOrWhiteSpace(storedName))
                {
                    string candidate = LibraryStorageService.SanitizeDeviceFolderName(storedName);
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        Directory.Exists(Path.Combine(DestinationPath, candidate)))
                    {
                        DeviceSubdir = candidate;
                        archiveFolderLocked = true;
                        await PicHarbor.Core.Search.ArchiveRepository
                            .SetDeviceArchiveFolderAsync(DestinationPath, uid, candidate)
                            .ConfigureAwait(true);
                        AddLog($"[INFO] 归档文件夹沿用既有目录：{DeviceSubdir}");
                        return true;
                    }
                }

                // ③ 显示名对不上（用户改过显示名）→ 从已备份文件的相对路径推导真实归档目录名。
                string? inferred = await PicHarbor.Core.Search.ArchiveRepository
                    .InferDeviceArchiveFolderFromHistoryAsync(DestinationPath, uid)
                    .ConfigureAwait(true);

                if (!string.IsNullOrWhiteSpace(inferred))
                {
                    string inferredFolder = LibraryStorageService.SanitizeDeviceFolderName(inferred);
                    if (!string.IsNullOrWhiteSpace(inferredFolder) &&
                        Directory.Exists(Path.Combine(DestinationPath, inferredFolder)))
                    {
                        DeviceSubdir = inferredFolder;
                        archiveFolderLocked = true;
                        await PicHarbor.Core.Search.ArchiveRepository
                            .SetDeviceArchiveFolderAsync(DestinationPath, uid, inferredFolder)
                            .ConfigureAwait(true);
                        AddLog($"[INFO] 归档文件夹由备份历史推导：{DeviceSubdir}");
                        return true;
                    }
                }
            }
            catch
            {
                // 读库失败时退回到询问用户。
            }
        }

        // ③ 库里查不到这台设备 → 真正的新设备，弹框确认（唯一一次机会）。
        string suggested = string.IsNullOrWhiteSpace(DeviceSubdir)
            ? (string.IsNullOrWhiteSpace(DetectedDeviceModel) ? "iPhone" : DetectedDeviceModel)
            : DeviceSubdir;

        var dialog = new ArchiveFolderDialog(suggested, name => ValidateArchiveFolderNameAsync(name, uid))
        {
            Owner = Application.Current?.MainWindow
        };

        dialog.ShowDialog();
        if (!dialog.Confirmed)
        {
            return false;
        }

        DeviceSubdir = LibraryStorageService.SanitizeDeviceFolderName(dialog.FolderName);
        archiveFolderLocked = true;
        SaveAndroidConfig();

        if (archiveReady && hasUid)
        {
            try
            {
                await PicHarbor.Core.Search.ArchiveRepository
                    .SetDeviceArchiveFolderAsync(DestinationPath, uid, DeviceSubdir)
                    .ConfigureAwait(true);
            }
            catch
            {
                // 写库失败不影响本次备份；下次会走 ② 兜底。
            }
        }

        AddLog($"[INFO] 归档文件夹已确定为 {DeviceSubdir}，之后不可更改。");
        return true;
    }

    /// <summary>归档文件夹名校验：与<b>其它</b>设备已占用的名字冲突时拒绝（按设备身份排除自己）。</summary>
    private async Task<string?> ValidateArchiveFolderNameAsync(string name, string uid)
    {
        string sanitized = LibraryStorageService.SanitizeDeviceFolderName(name);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return App.GetString("ArchiveFolderInvalid", "该名称不可用作文件夹名，请换一个。");
        }

        if (string.IsNullOrWhiteSpace(DestinationPath) || !Directory.Exists(DestinationPath))
        {
            return null;
        }

        try
        {
            bool taken = await PicHarbor.Core.Search.ArchiveRepository
                .IsDeviceArchiveFolderTakenByOtherAsync(DestinationPath, sanitized, uid)
                .ConfigureAwait(true);

            return taken
                ? string.Format(App.GetString("FmtArchiveFolderTaken", "名称「{0}」已被另一台设备使用，请换一个。"), sanitized)
                : null;
        }
        catch
        {
            return null;
        }
    }

    [ObservableProperty]
    private string selectedScheme = "month (YYYY-MM)";

    [ObservableProperty]
    private bool isTransferring = false;

    [ObservableProperty]
    private double progressPercentage = 0;

    [ObservableProperty]
    private string currentFileName = "Ready";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferringSubtitle))]
    private string speedText = "0.0 MB/s";

    [ObservableProperty]
    private int copiedCount = 0;

    [ObservableProperty]
    private int remainingFilesCount = 0;

    [ObservableProperty]
    private int totalFilesCount = 0;

    [ObservableProperty]
    private int plannedItemCount;

    public double SpeedBytesPerSecond { get; private set; }

    [ObservableProperty]
    private int skippedCount = 0;

    [ObservableProperty]
    private int failedCount = 0;

    [ObservableProperty]
    private string transferredSizeText = "0 B / 0 B";

    [ObservableProperty]
    private string etaText = "--";

    [ObservableProperty]
    private string progressText = App.GetString("MsgReady", "准备就绪");

    [ObservableProperty]
    private bool isDetailModalOpen = false;

    [ObservableProperty]
    private string detailModalTitle = "";

    [ObservableProperty]
    private ObservableCollection<TransferItemDetail> detailItems = new();

    private readonly List<TransferItemDetail> copiedDetails = new();
    private readonly List<TransferItemDetail> skippedDetails = new();
    private readonly List<TransferItemDetail> failedDetails = new();

    [RelayCommand]
    private void ShowCopiedDetails()
    {
        DetailModalTitle = App.GetString("IPhoneDetailCopied", "📱 iPhone 备份 已传输 / 已复制文件明细 (Copied)");
        DetailItems = new ObservableCollection<TransferItemDetail>(copiedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowSkippedDetails()
    {
        DetailModalTitle = App.GetString("IPhoneDetailSkipped", "📱 iPhone 备份 已跳过文件明细 (Skipped - 已存在/已增量归档)");
        DetailItems = new ObservableCollection<TransferItemDetail>(skippedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void ShowFailedDetails()
    {
        DetailModalTitle = App.GetString("IPhoneDetailFailed", "⚠️ iPhone 备份 失败文件明细 (Failed)");
        DetailItems = new ObservableCollection<TransferItemDetail>(failedDetails);
        IsDetailModalOpen = true;
    }

    [RelayCommand]
    private void CloseDetailModal()
    {
        IsDetailModalOpen = false;
    }

    // --- Scope Properties ---
    [ObservableProperty]
    private ScopeMode scopeMode = ScopeMode.All;

    public bool IsScopeAll
    {
        get => ScopeMode == ScopeMode.All;
        set
        {
            if (value && ScopeMode != ScopeMode.All)
            {
                ScopeMode = ScopeMode.All;
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeDateRange
    {
        get => ScopeMode == ScopeMode.Date;
        set
        {
            if (value && ScopeMode != ScopeMode.Date)
            {
                ScopeMode = ScopeMode.Date;
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeSubfolder
    {
        get => ScopeMode == ScopeMode.Folder;
        set
        {
            if (value && ScopeMode != ScopeMode.Folder)
            {
                ScopeMode = ScopeMode.Folder;
                NotifyScopeProperties();
            }
        }
    }

    public bool IsScopeManualSelection
    {
        get => ScopeMode == ScopeMode.Manual;
        set
        {
            if (value && ScopeMode != ScopeMode.Manual)
            {
                ScopeMode = ScopeMode.Manual;
                NotifyScopeProperties();
            }
        }
    }

    private void NotifyScopeProperties()
    {
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeDateRange));
        OnPropertyChanged(nameof(IsScopeSubfolder));
        OnPropertyChanged(nameof(IsScopeManualSelection));
    }

    [ObservableProperty]
    private DateTime? scopeDateFrom;

    [ObservableProperty]
    private DateTime? scopeDateTo;

    [ObservableProperty]
    private string scopeDateFromText = "";

    [ObservableProperty]
    private string scopeDateToText = "";

    partial void OnScopeDateFromChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? "";
        if (scopeDateFromText != formatted)
        {
            ScopeDateFromText = formatted;
        }
    }

    partial void OnScopeDateToChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? "";
        if (scopeDateToText != formatted)
        {
            ScopeDateToText = formatted;
        }
    }

    public ObservableCollection<SubfolderOptionViewModel> Subfolders { get; } = new();

    [RelayCommand]
    private void ClearDateRange()
    {
        ScopeDateFrom = null;
        ScopeDateTo = null;
    }

    [RelayCommand]
    private void SetDatePresetLast30Days()
    {
        ScopeDateTo = DateTime.Today;
        ScopeDateFrom = DateTime.Today.AddDays(-30);
    }

    [RelayCommand]
    private void SetDatePresetLast90Days()
    {
        ScopeDateTo = DateTime.Today;
        ScopeDateFrom = DateTime.Today.AddDays(-90);
    }

    [RelayCommand]
    private void SetDatePresetLast1Year()
    {
        ScopeDateTo = DateTime.Today;
        ScopeDateFrom = DateTime.Today.AddYears(-1);
    }

    [RelayCommand]
    private void SetDatePresetThisYear()
    {
        ScopeDateTo = DateTime.Today;
        ScopeDateFrom = new DateTime(DateTime.Today.Year, 1, 1);
    }

    [RelayCommand]
    private async Task RefreshSubfoldersAsync()
    {
        try
        {
            using var client = new AfcIPhoneClient(TimeSpan.FromSeconds(10));
            await client.ConnectAsync().ConfigureAwait(false);
            var childNames = await client.ListDirectoryAsync("/DCIM/").ConfigureAwait(false);

            var existingChecked = Subfolders.Where(s => s.IsChecked).Select(s => s.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hadItems = Subfolders.Count > 0;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Subfolders.Clear();
                foreach (var name in childNames)
                {
                    if (name.StartsWith(".")) continue;
                    bool isChecked = !hadItems || existingChecked.Contains(name);
                    Subfolders.Add(new SubfolderOptionViewModel
                    {
                        FolderName = name,
                        RelativePath = name,
                        IsChecked = isChecked
                    });
                }
            });
        }
        catch (Exception ex)
        {
            AddLog($"[INFO] Subfolder scan info: {ex.Message}");
        }
    }

    [ObservableProperty]
    private bool enableAndroidSync = false;


    [ObservableProperty]
    private string androidFtpHost = "192.168.1.100";

    [ObservableProperty]
    private int androidFtpPort = 2121;

    [ObservableProperty]
    private string androidFtpUser = "anonymous";

    [ObservableProperty]
    private string androidFtpPassword = "";

    [ObservableProperty]
    private string androidTargetDir = "/DCIM/PicHarbor/iPhone/";

    [ObservableProperty]
    private string androidDeviceId = "";

    [ObservableProperty]
    private string androidTestStatus = "";
    private readonly StickyText androidTestSticky = new();

    public ObservableCollection<string> OrganizeSchemes { get; } = new()
    {
        "month (YYYY-MM)",
        "year-month (YYYY\\YYYY-MM)",
        "year (YYYY)",
        "flat"
    };

    public ObservableCollection<string> LogEntries { get; } = new()
    {
        "[INFO] PicHarbor Core v1.0 Ready.",
        "[INFO] Select destination path and click 'Start Incremental Backup'."
    };

    public BackupViewModel() : this(null) { }

    public BackupViewModel(Action<string>? onPathChangedCallback)
    {
        this.onPathChangedCallback = onPathChangedCallback;
        LoadConfig();
    }

    private void LoadConfig()
    {
        var config = Config.AppSettings.Load();
        EnableAndroidSync = config.EnableAndroidSync;
        AndroidFtpHost = config.AndroidFtpHost;
        AndroidFtpPort = config.AndroidFtpPort;
        AndroidFtpUser = config.AndroidFtpUser;
        AndroidFtpPassword = config.AndroidFtpPassword;
        AndroidTargetDir = PicHarbor.Core.Android.AndroidRemoteLayout.Normalize(config.AndroidTargetDir);

        // 设备标识统一使用备份页的字段（AndroidDeviceId 已退役）。
        suppressAndroidDeviceIdSave = true;
        try
        {
            AndroidDeviceId = config.AndroidBackupDeviceId;
        }
        finally
        {
            suppressAndroidDeviceIdSave = false;
        }

        // iPhone：用户重命名过的显示名优先。
        // 归档文件夹名由归档库持有，首次备份前通过 EnsureArchiveFolderAsync 确定。
        if (!string.IsNullOrWhiteSpace(config.IPhoneDeviceName))
        {
            DetectedDeviceModel = config.IPhoneDeviceName;
            displayNameLocked = true;
        }
    }

    /// <summary>加载配置期间抑制标识回写，避免启动时覆盖用户设置。</summary>
    private bool suppressAndroidDeviceIdSave;

    public void SaveAndroidConfig()
    {
        var config = Config.AppSettings.Load();
        config.EnableAndroidSync = EnableAndroidSync;
        config.AndroidFtpHost = AndroidFtpHost;
        config.AndroidFtpPort = AndroidFtpPort;
        config.AndroidFtpUser = AndroidFtpUser;
        config.AndroidFtpPassword = AndroidFtpPassword;
        config.AndroidTargetDir = PicHarbor.Core.Android.AndroidRemoteLayout.RootDirectory;
        config.AndroidBackupDeviceId = AndroidDeviceId;

        // iPhone 显示名：未由用户设定时不写配置，保持回落设备自报名字的语义。
        config.IPhoneDeviceName = displayNameLocked ? DetectedDeviceModel : string.Empty;

        Config.AppSettings.Save(config);
    }

    partial void OnSelectedSchemeChanged(string value) => SaveAndroidConfig();
    partial void OnEnableAndroidSyncChanged(bool value) => SaveAndroidConfig();
    partial void OnAndroidFtpHostChanged(string value) => SaveAndroidConfig();
    partial void OnAndroidFtpPortChanged(int value) => SaveAndroidConfig();
    partial void OnAndroidFtpUserChanged(string value) => SaveAndroidConfig();
    partial void OnAndroidFtpPasswordChanged(string value) => SaveAndroidConfig();

    partial void OnAndroidTargetDirChanged(string value)
    {
        // 目录已固定：任何偏离都收敛回常量。
        string normalized = PicHarbor.Core.Android.AndroidRemoteLayout.Normalize(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
        {
            AndroidTargetDir = normalized;
            return;
        }

        SaveAndroidConfig();
    }

    partial void OnAndroidDeviceIdChanged(string value)
    {
        if (suppressAndroidDeviceIdSave) return;
        SaveAndroidConfig();
    }

    partial void OnDestinationPathChanged(string value)
    {
        onPathChangedCallback?.Invoke(value);
    }

    [RelayCommand]
    private void BrowseDestination()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = App.GetString("IPhoneBrowseTitle", "选择 iPhone 备份目标保存目录"),
            InitialDirectory = Directory.Exists(DestinationPath) ? DestinationPath : string.Empty
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            DestinationPath = dialog.FolderName;
        }
    }

    [RelayCommand]
    private async Task StartBackupAsync()
    {
        if (PicHarbor.Gui.Updates.UpdateWorkGate.IsInstalling) return;
        if (IsTransferring) return;

        if (ScopeMode == ScopeMode.Manual)
        {
            ScopeMode = ScopeMode.All;
            NotifyScopeProperties();
        }

        if (string.IsNullOrWhiteSpace(DestinationPath))
        {
            AddLog("[ERROR] Destination path cannot be empty.");
            return;
        }

        if (!await EnsureArchiveFolderAsync().ConfigureAwait(true))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DestinationPath);
            if (!await PicHarbor.Gui.Util.BackupPreferences.EnsureArchiveProtectionAsync(DestinationPath))
            { AddLog(App.GetString("LibraryProtectionUnavailable","无法确认图库保护状态，请先解锁或修复应用锁。"));return; }
        }
        catch(Exception ex) { AddLog(ex.Message);return; }

        IsTransferring = true;
        backupCts = new CancellationTokenSource();
        CancellationToken ct = backupCts.Token;

        ProgressPercentage = 0;
        CopiedCount = 0;
        RemainingFilesCount = 0;
        TotalFilesCount = 0;
        PlannedItemCount = 0;
        SpeedBytesPerSecond = 0;
        SkippedCount = 0;
        FailedCount = 0;
        TransferredSizeText = "0 B / 0 B";
        EtaText = "--";
        ProgressText = App.GetString("IPhoneBackupInit", "正在初始化 iPhone 增量备份...");

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            copiedDetails.Clear();
            skippedDetails.Clear();
            failedDetails.Clear();
        });

        AddLog($"[START] Initializing backup to {DestinationPath}...");

        try
        {
            await Task.Run(async () =>
            {
                var preflight = new PreflightChecks();
                await preflight.EnsureDriverServiceReachableAsync(ct).ConfigureAwait(false);

                TimeSpan readTimeout = TimeSpan.FromSeconds(Math.Clamp(PicHarbor.Gui.Config.AppSettings.Load().ReadTimeoutSeconds, 10, 300));
                using var client = new AfcIPhoneClient(readTimeout);
                AddLog("[INFO] Connecting to iPhone via AFC...");
                await client.ConnectAsync(ct).ConfigureAwait(false);

                DeviceInfo? device = client.Device;
                AddLog($"[INFO] Connected: {device?.Name ?? "iPhone"} ({device?.ProductType ?? "iOS"})");

                AddLog("[INFO] Scanning /DCIM/ and /PhotoData/CPLAssets/ ...");
                var enumerator = new DcimEnumerator(client);
                UsbMediaScanResult scanResult = await enumerator.EnumerateMediaRootsAsync(includeCplAssets: true, cancellationToken: ct).ConfigureAwait(false);
                await PauseGate.WaitAsync(ct).ConfigureAwait(false);
                var files = scanResult.Files.ToList();
                long totalBytes = 0;

                AddLog($"[INFO] USB 扫描完成：{scanResult.Diagnostics.FormatSummary()}");
                if (scanResult.Diagnostics.FormatGuidance() is { } guidance)
                {
                    AddLog($"[INFO] {guidance}");
                }

                DateTime? dateFrom = DateTime.TryParse(ScopeDateFromText, out var df) ? df : null;
                DateTime? dateTo = DateTime.TryParse(ScopeDateToText, out var dt) ? dt : null;

                // Discover subfolders from scanned media
                var discoveredFolders = files.Select(f => IPhoneBackupScopeResolver.GetSubfolderName(f.Path))
                                             .Where(name => !string.IsNullOrWhiteSpace(name))
                                             .Distinct(StringComparer.OrdinalIgnoreCase)
                                             .ToList();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var existingChecked = Subfolders.Where(s => s.IsChecked).Select(s => s.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    bool hadItems = Subfolders.Count > 0;
                    foreach (var folder in discoveredFolders)
                    {
                        if (!Subfolders.Any(s => s.FolderName.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                        {
                            Subfolders.Add(new SubfolderOptionViewModel
                            {
                                FolderName = folder,
                                RelativePath = folder,
                                IsChecked = !hadItems || existingChecked.Contains(folder)
                            });
                        }
                    }
                });

                var selectedSubfolders = ScopeMode == ScopeMode.Folder
                    ? Subfolders.Where(s => s.IsChecked).Select(s => s.FolderName).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : null;

                var criteria = new IPhoneBackupScopeCriteria
                {
                    ScopeMode = ScopeMode,
                    DateFrom = dateFrom,
                    DateTo = dateTo,
                    SelectedSubfolders = selectedSubfolders
                };

                files = IPhoneBackupScopeResolver.Filter(files, criteria);

                totalBytes = files.Sum(f => f.Size);
                int itemCount = LivePhotoDetector.CountDisplayedItems(files.Select(f => f.Path));
                await Application.Current.Dispatcher.InvokeAsync(() => PlannedItemCount = itemCount);
                AddLog($"[INFO] Found {itemCount:N0} items ({files.Count:N0} files, {ByteSize.Humanize(totalBytes)}).");

                preflight.EnsureDestinationWritable(DestinationPath);
                preflight.EnsureSufficientFreeSpace(DestinationPath, totalBytes);

                OrganizeScheme scheme = ParseSchemeToken(SelectedScheme);
                using var journal = TransferJournal.Open(DestinationPath);
                journal.BindDevice(device?.Udid);
                DateTimeOffset runStartedAt = DateTimeOffset.UtcNow;

                long backupSessionId = 0;
                if (device is not null)
                {
                    string effectiveName = journal.RegisterOrUpdateDevice(device.Udid, device.Name, device.ProductType, device.Udid, "iPhone", runStartedAt);
                    if (!string.IsNullOrWhiteSpace(device.SerialNumber))
                    {
                        DeviceIdentityService.TryInheritConnectedIPhone(
                            DestinationPath,
                            device.Udid,
                            device.SerialNumber,
                            device.ProductType,
                            device.Name);
                    }
                    backupSessionId = journal.BeginBackupSession(device.Udid, effectiveName, device.ProductType, runStartedAt);
                }

                foreach (RemoteFile file in files)
                {
                    journal.EnsurePending(file);
                }

                var progressModel = new TransferProgress(files.Count, totalBytes);
                var progressTarget = new Progress<ProgressSnapshot>(UpdateSnapshotUI);
                using var reporter = new ObservableProgressReporter(progressTarget, TimeSpan.FromMilliseconds(200));
                reporter.FileCompleted += (s, result) =>
                {
                    AddLog($"[{result.Status.ToString().ToUpper()}] {result.RelativeDestPath ?? result.File.Path}");
                };

                reporter.Start(progressModel);

                var fallbackRoots = LibraryStorageService.FindAllExistingLibraryRoots()
                    .Where(root => !string.Equals(root, DestinationPath, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var fallbackJournals = new List<TransferJournal>();
                foreach (string fRoot in fallbackRoots)
                {
                    try { fallbackJournals.Add(TransferJournal.OpenReadOnly(fRoot)); } catch { }
                }

                try
                {
                    DisconnectEscapeHatch escapeHatch = new(DestinationPath, new TerminateProcessTerminator());
                    var currentSettings = PicHarbor.Gui.Config.AppSettings.Load();
                    using var copier = new FileCopier(
                        client, journal, new DateFolderOrganizer(), new ExifMetadataExtractor(), DestinationPath, scheme,
                        readTimeout: TimeSpan.FromSeconds(Math.Clamp(currentSettings.ReadTimeoutSeconds, 10, 300)), onBytesStreamed: progressModel.RecordBytes, verifyHash: false,
                        onDisconnect: escapeHatch.Activate,
                        deviceSubfolder: DeviceSubdir,
                        fallbackJournals: fallbackJournals,
                        strictVerification: currentSettings.StrictBackupVerification,
                        fastVerification: currentSettings.FastBackupVerification,
                        rebackupDeleted: currentSettings.RebackupDeletedPhotos,
                        deletedPhotoDecision: PicHarbor.Gui.Util.BackupPreferences.DecideDeletedPhoto);

                    copier.CleanStaging();

                    int copied = 0, skipped = 0, failed = 0;
                    long bytesCopied = 0;
                    var stopwatch = Stopwatch.StartNew();

                    foreach (RemoteFile file in files)
                    {
                        await PauseGate.WaitAsync(ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        progressModel.StartFile(DateFolderOrganizer.ExtractFileName(file.Path), file.Size);

                        CopyResult result = await copier.CopyAsync(file, ct).ConfigureAwait(false);

                        if (result.Status == CopyStatus.Skipped)
                        {
                            progressModel.RecordSkippedBytes(file.Size);
                        }

                        progressModel.CompleteFile(result.Status);
                        reporter.OnFileCompleted(result);

                        string? relPath = result.RelativeDestPath;
                        if (string.IsNullOrWhiteSpace(relPath))
                        {
                            relPath = journal.GetDestRelativePath(file.Path, file.Size)
                                      ?? new DateFolderOrganizer().GetRelativeDestination(file, null, scheme, DeviceSubdir);
                        }

                        string fullDestPath = !string.IsNullOrWhiteSpace(relPath)
                            ? Path.Combine(DestinationPath, relPath)
                            : string.Empty;

                        var detailItem = new TransferItemDetail
                        {
                            SourcePath = file.Path,
                            TargetPath = relPath ?? string.Empty,
                            FullPath = fullDestPath,
                            FileSizeText = FormatBytes(file.Size),
                            StatusText = result.Status.ToString(),
                            Details = result.Error ?? (result.Status == CopyStatus.Skipped ? App.GetString("MsgStatusSkipped", "已存在 / 增量跳过") : App.GetString("MsgStatusSuccess", "成功"))
                        };

                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            switch (result.Status)
                            {
                                case CopyStatus.Copied:
                                    copied++;
                                    bytesCopied += result.BytesCopied;
                                    copiedDetails.Add(detailItem);
                                    if (backupSessionId > 0 && !string.IsNullOrWhiteSpace(relPath))
                                    {
                                        journal.RecordHistoryItem(backupSessionId, file.Path, relPath, file.Size, DateTimeOffset.UtcNow, Path.GetExtension(file.Path).TrimStart('.'));
                                    }
                                    break;
                                case CopyStatus.Skipped:
                                    skipped++;
                                    skippedDetails.Add(detailItem);
                                    break;
                                case CopyStatus.Failed:
                                    failed++;
                                    failedDetails.Add(detailItem);
                                    break;
                            }
                        });
                    }

                    await PauseGate.WaitAsync(ct).ConfigureAwait(false);
                    if (copier.SuspectedOptimizedCount > 0)
                    {
                        AddLog($"[INFO] 发现 {copier.SuspectedOptimizedCount:N0} 个较小体积的 iCloud 本地同步 JPEG（<500 KB），可能为优化版缩略图；已完整保留，如需原图请在设备端下载原片后重新备份。");
                    }
                    stopwatch.Stop();
                    if (backupSessionId > 0)
                    {
                        journal.CompleteBackupSession(backupSessionId, copied, bytesCopied, failed > 0 ? "Partial" : "Completed");
                    }
                    journal.RecordRun(runStartedAt, DateTimeOffset.UtcNow, "copy-gui", copied, skipped, failed, 0, device?.Udid);

                    new SummaryWriter().Write(
                        DestinationPath, journal.ReadManifest(), journal.ReadDevices(), journal.ReadRunsSummary(), DateTimeOffset.UtcNow);

                    AddLog($"[SUCCESS] Completed: {copied} copied, {skipped} skipped, {failed} failed in {stopwatch.Elapsed.TotalSeconds:F1}s.");
                }
                finally
                {
                    if(File.Exists(TransferJournal.ResolveDatabasePath(DestinationPath)))
                    {
                        try { var catalog=new LibraryCatalog(DestinationPath);catalog.ReadMedia();catalog.Save(); }
                        catch(Exception ex) { AddLog("[LIBRARY] "+ex.Message); }
                    }
                    foreach (var fj in fallbackJournals)
                    {
                        fj.Dispose();
                    }
                }
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            AddLog("[WARNING] Backup stopped by user. Progress saved in SQLite manifest.");
        }
        catch (PreflightException ex)
        {
            AddLog($"[ERROR] Preflight failed: {ex.Message}");
        }
        catch (DeviceException ex)
        {
            AddLog($"[ERROR] Device error: {ex.Message}");
        }
        catch (Exception ex)
        {
            AddLog($"[ERROR] {ex.Message}");
        }
        finally
        {
            PauseGate.Resume();
            IsTransferring = false;
            SpeedText = "0.0 MB/s";
            CurrentFileName = "Idle";
        }
    }

    [RelayCommand]
    private void StopBackup()
    {
        if (!IsTransferring) return;

        backupCts?.Cancel();
        AddLog("[CANCELING] Stopping transfer cleanly...");
    }

    [RelayCommand]
    private async Task DryRunAsync()
    {
        if (IsTransferring) return;

        AddLog("[DRY RUN] Starting preview scan...");
        try
        {
            await Task.Run(async () =>
            {
                using var client = new AfcIPhoneClient(TimeSpan.FromSeconds(10));
                await client.ConnectAsync().ConfigureAwait(false);
                var enumerator = new DcimEnumerator(client);
                var organizer = new DateFolderOrganizer();
                OrganizeScheme scheme = ParseSchemeToken(SelectedScheme);

                UsbMediaScanResult scanResult = await enumerator.EnumerateMediaRootsAsync(includeCplAssets: true).ConfigureAwait(false);
                AddLog($"[DRY RUN] {scanResult.Diagnostics.FormatSummary()}");
                if (scanResult.Diagnostics.FormatGuidance() is { } guidance)
                {
                    AddLog($"[DRY RUN] {guidance}");
                }

                int count = 0;
                foreach (RemoteFile file in scanResult.Files)
                {
                    count++;
                    string relative = organizer.GetRelativeDestination(file, null, scheme);
                    if (count <= 10)
                    {
                        AddLog($"[DRY RUN] Would copy: {file.Path} -> {relative}");
                    }
                }

                AddLog($"[DRY RUN] Total {count:N0} files scanned. No files written.");
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AddLog($"[DRY RUN ERROR] {ex.Message}");
        }
    }

    private void UpdateSnapshotUI(ProgressSnapshot snapshot)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ProgressPercentage = snapshot.ByteFraction * 100;
            CopiedCount = snapshot.CopiedFiles;
            SkippedCount = snapshot.SkippedFiles;
            FailedCount = snapshot.FailedFiles;
            RemainingFilesCount = Math.Max(0, snapshot.TotalFiles - snapshot.ProcessedFiles);
            TotalFilesCount = snapshot.TotalFiles;
            TransferredSizeText = $"{FormatBytes(snapshot.ProcessedBytes)} / {FormatBytes(snapshot.TotalBytes)}";
            EtaText = snapshot.Eta is TimeSpan eta
                ? FormatTimeSpan(eta)
                : (snapshot.ByteFraction >= 1.0 ? App.GetString("MsgBackupCompleted", "备份完成") : App.GetString("MsgCalculating", "计算中..."));
            int items = PlannedItemCount > 0 ? PlannedItemCount : snapshot.TotalFiles;
            ProgressText = string.Format(
                App.GetString("FmtBackupProgress", "{0:F1}% · {1:N0} 张（文件 {2:N0}/{3:N0}） - {4}"),
                snapshot.ByteFraction * 100,
                items,
                snapshot.ProcessedFiles,
                snapshot.TotalFiles,
                FormatSpeed(snapshot.CurrentBytesPerSecond));

            SpeedBytesPerSecond = snapshot.CurrentBytesPerSecond;
            double mbps = snapshot.CurrentBytesPerSecond / 1024d / 1024d;
            SpeedText = $"{mbps:F1} MB/s";
            CurrentFileName = string.IsNullOrWhiteSpace(snapshot.CurrentFileName)
                ? "In progress..."
                : snapshot.CurrentFileName;
        });
    }

    private static string FormatBytes(long bytes)
    {
        string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        double dblSByte = bytes;
        while (dblSByte >= 1024 && i < suffixes.Length - 1)
        {
            dblSByte /= 1024;
            i++;
        }
        return $"{dblSByte:0.##} {suffixes[i]}";
    }

    private static string FormatSpeed(double bytesPerSecond) => $"{FormatBytes((long)bytesPerSecond)}/s";

    private static string FormatTimeSpan(TimeSpan span) => UiText.Duration(span);

    private void AddLog(string message)
    {
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            LogEntries.Add(message);
            if (LogEntries.Count > 500)
            {
                LogEntries.RemoveAt(0);
            }
        });
    }

    [RelayCommand]
    private async Task TestAndroidConnectionAsync()
    {
        AndroidTestStatus = androidTestSticky.Set("AndroidTestRunning", "正在测试 FTP 连接...");
        try
        {
            await Task.Run(async () =>
            {
                using var ftp = new PicHarbor.Core.Android.SimpleFtpClient();
                await ftp.ConnectAsync(AndroidFtpHost, AndroidFtpPort, AndroidFtpUser, AndroidFtpPassword).ConfigureAwait(false);

                // 只解析身份并核对，不写设备端文件（测试连接应为只读操作）。
                var identity = await PicHarbor.Core.Android.AndroidDeviceDetector
                    .ResolveIdentityAsync(ftp, AndroidTargetDir, AndroidDeviceId).ConfigureAwait(false);

                string baseline = AndroidDeviceId;
                string resolvedId = string.IsNullOrWhiteSpace(identity.DeviceId) ? baseline : identity.DeviceId;

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    AndroidDeviceId = resolvedId;

                    AndroidTestStatus = identity.Match switch
                    {
                        PicHarbor.Core.Android.DeviceIdentityMatch.Matched =>
                            androidTestSticky.Set("FmtAndroidTestOk", "连接成功！设备 ID: {0}", resolvedId),
                        PicHarbor.Core.Android.DeviceIdentityMatch.Mismatched =>
                            androidTestSticky.Set("FmtAndroidTestMismatch", "连接成功，但设备标识不符（远端 {0} / 本机 {1}），请确认是否连错了 FTP 设备。", identity.RemoteId ?? "-", baseline),
                        PicHarbor.Core.Android.DeviceIdentityMatch.Unverifiable =>
                            androidTestSticky.Set("FmtAndroidTestUnverifiable", "连接成功，但设备端缺少识别文件，无法核对身份（本机标识 {0}）。", baseline),
                        _ =>
                            androidTestSticky.Set("FmtAndroidTestOk", "连接成功！设备 ID: {0}", resolvedId)
                    };

                    SaveAndroidConfig();
                });
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AndroidTestStatus = androidTestSticky.Set("FmtAndroidTestFail", "连接失败: {0}", ex.Message);
        }
    }

    private static OrganizeScheme ParseSchemeToken(string schemeText)
    {
        if (schemeText.StartsWith("year-month")) return OrganizeScheme.YearMonth;
        if (schemeText.StartsWith("year")) return OrganizeScheme.Year;
        if (schemeText.StartsWith("day")) return OrganizeScheme.Day;
        if (schemeText.StartsWith("flat")) return OrganizeScheme.Flat;
        return OrganizeScheme.Month;
    }

    private (List<string> existing, List<string> missing) FilterDetailPaths(object? parameter)
    {
        var existing = new List<string>();
        var missing = new List<string>();

        if (parameter is null) return (existing, missing);

        var items = new List<TransferItemDetail>();
        if (parameter is TransferItemDetail singleItem)
        {
            items.Add(singleItem);
        }
        else if (parameter is System.Collections.IEnumerable enumerable)
        {
            foreach (var element in enumerable)
            {
                if (element is TransferItemDetail item)
                {
                    items.Add(item);
                }
            }
        }

        foreach (var item in items)
        {
            string candidate = item.FullPath;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                candidate = item.TargetPath;
            }
            if (!string.IsNullOrWhiteSpace(candidate) && !Path.IsPathRooted(candidate) && !string.IsNullOrWhiteSpace(DestinationPath))
            {
                candidate = Path.Combine(DestinationPath, candidate);
            }

            if (!string.IsNullOrWhiteSpace(candidate))
            {
                if (File.Exists(candidate))
                {
                    existing.Add(candidate);
                }
                else
                {
                    missing.Add(candidate);
                }
            }
        }

        if (missing.Count > 0)
        {
            MessageBox.Show(
                UiText.MissingFiles(missing.Count, missing),
                App.GetString("MsgFileNotFound", "文件不存在"), MessageBoxButton.OK, MessageBoxImage.Warning);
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
            IntPtr hwnd = GetMainWindowHandle();
            ShellServices.OpenWith(existing[0], hwnd);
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
            IntPtr hwnd = GetMainWindowHandle();
            ShellServices.ShowProperties(existing, hwnd);
        }
    }

    private static IntPtr GetMainWindowHandle()
    {
        var window = Application.Current.MainWindow;
        return window is not null ? new System.Windows.Interop.WindowInteropHelper(window).Handle : IntPtr.Zero;
    }
}
