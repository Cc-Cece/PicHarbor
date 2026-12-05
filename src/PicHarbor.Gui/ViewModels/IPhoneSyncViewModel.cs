using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.IPhoneSync;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Transfer;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.ViewModels;

public partial class SubfolderOptionViewModel : ObservableObject
{
    public string FolderName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;

    [ObservableProperty]
    private bool isChecked = true;

    public Action? OnCheckedChanged { get; set; }

    partial void OnIsCheckedChanged(bool value) => OnCheckedChanged?.Invoke();
}

public partial class ManualSelectedItemViewModel : ObservableObject
{
    public string RelativePath { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;

    public string FileName => string.IsNullOrWhiteSpace(RelativePath)
        ? string.Empty
        : Path.GetFileName((RelativePath.StartsWith("#media/", StringComparison.Ordinal) ? FullPath : RelativePath).Replace('/', Path.DirectorySeparatorChar));

    public string FormatUpper
    {
        get
        {
            string ext = Path.GetExtension(FileName);
            return string.IsNullOrEmpty(ext) ? string.Empty : ext.TrimStart('.').ToUpperInvariant();
        }
    }

    public string CapturedAt { get; set; } = string.Empty;
    public string SizeText { get; set; } = string.Empty;
    public long SizeBytes { get; set; }

    public string DisplayCapturedAt
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CapturedAt) || CapturedAt == "N/A")
            {
                return "N/A";
            }

            return DateTime.TryParse(CapturedAt, out DateTime dt)
                ? dt.ToString("yyyy-MM-dd HH:mm")
                : CapturedAt.Replace('T', ' ');
        }
    }

    [ObservableProperty]
    private bool isAutofilled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThumbnailLoaded))]
    private ImageSource? thumbnailImage;

    public bool IsThumbnailLoaded => ThumbnailImage is not null;
}

public partial class IPhoneSyncViewModel : ObservableObject
{
    private readonly IPhoneSyncServices services;

    public TransferPauseGate PauseGate { get; } = new();

    public IPhoneSyncViewModel() : this(IPhoneSyncServices.CreateWpfDefault()) { }

    public IPhoneSyncViewModel(IPhoneSyncServices services)
    {
        this.services = services;
    }

    [ObservableProperty]
    private string archivePath = string.Empty;

    [ObservableProperty]
    private string deviceModel = "iPhone 15 Pro";

    /// <summary>Device UDID (unique identifier) when known; journal records are keyed by it.</summary>
    [ObservableProperty]
    private string? deviceUdid;

    partial void OnDeviceUdidChanged(string? value)
    {
        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
        OnPropertyChanged(nameof(EffectiveSyncFolder));
    }

    private string? stickyFolderName;
    private bool stickyResolvedForCurrentIdentity;

    /// <summary>Journal lookup key for the currently selected device.</summary>
    public IPhoneDeviceRef GetDeviceRef() => new(DeviceUdid, DeviceModel);

    private string ResolveSyncFolderDeviceName() =>
        IPhoneSyncScopeService.ResolveSyncFolderDeviceName(stickyFolderName, DeviceModel);

    public void ApplyDeviceIdentity(string? udid, string? displayName, string? productType)
    {
        IPhoneDeviceIdentityResult res = services.ScopeService.ApplyDeviceIdentity(
            ArchivePath, DeviceUdid, DeviceModel, stickyResolvedForCurrentIdentity, udid, displayName, productType);

        if (!res.Changed)
        {
            return;
        }

        DeviceUdid = res.DeviceUdid;
        DeviceModel = res.DeviceModel;
        if (res.UdidChanged)
        {
            HasExported = false;
        }

        stickyResolvedForCurrentIdentity = true;
        stickyFolderName = res.StickyFolderName;
        OnPropertyChanged(nameof(EffectiveSyncFolder));
        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
    }

    private void RefreshStickyFolderName(string? productType)
    {
        stickyResolvedForCurrentIdentity = true;
        stickyFolderName = services.ScopeService.ResolveStickyFolderName(ArchivePath, GetDeviceRef(), DeviceModel, productType);
        OnPropertyChanged(nameof(EffectiveSyncFolder));
    }

    [ObservableProperty]
    private string customSyncFolder = string.Empty;

    [ObservableProperty]
    private IPhoneAlbumMode albumMode = IPhoneAlbumMode.YearMonth;

    // --- Restore Scope Properties ---
    [ObservableProperty]
    private IPhoneRestoreScopeMode scopeMode = IPhoneRestoreScopeMode.All;

    public bool IsScopeAll
    {
        get => ScopeMode == IPhoneRestoreScopeMode.All;
        set
        {
            if (value && ScopeMode != IPhoneRestoreScopeMode.All)
            {
                ScopeMode = IPhoneRestoreScopeMode.All;
                NotifyScopeProperties();
                RecalculateScopeSummary();
            }
        }
    }

    public bool IsScopeManualSelection
    {
        get => ScopeMode == IPhoneRestoreScopeMode.ManualSelection;
        set
        {
            if (value && ScopeMode != IPhoneRestoreScopeMode.ManualSelection)
            {
                ScopeMode = IPhoneRestoreScopeMode.ManualSelection;
                NotifyScopeProperties();
                RecalculateScopeSummary();
            }
        }
    }

    private void NotifyScopeProperties()
    {
        OnPropertyChanged(nameof(IsScopeAll));
        OnPropertyChanged(nameof(IsScopeManualSelection));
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
            ScopeDateFromText = formatted;
        }

        RecalculateScopeSummary();
    }

    partial void OnScopeDateToChanged(DateTime? value)
    {
        string formatted = value?.ToString("yyyy-MM-dd") ?? string.Empty;
        if (scopeDateToText != formatted)
        {
            ScopeDateToText = formatted;
        }

        RecalculateScopeSummary();
    }

    partial void OnScopeDateFromTextChanged(string value)
    {
        if (DateTime.TryParse(value, out DateTime dt))
        {
            if (scopeDateFrom != dt.Date) scopeDateFrom = dt.Date;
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
            if (scopeDateTo != dt.Date) scopeDateTo = dt.Date;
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
    private string scopeSummaryText = "📊 当前筛选结果: 预计恢复 0 项 (照片 0，视频 0)，约 0 B";

    [ObservableProperty]
    private int manualSelectionCount;

    [ObservableProperty]
    private string manualSelectionCountText = "已选择 0 项媒体";

    [ObservableProperty]
    private string manualSelectionModalBtnText = "👁️ 查看/编辑清单 (0)";

    public bool HasManualSelections => ManualSelectionCount > 0;
    public bool HasNoManualSelections => ManualSelectionCount == 0;

    [ObservableProperty]
    private bool isManualModalOpen;

    public ObservableCollection<SubfolderNodeViewModel> FolderTree { get; } = new();

    public bool HasSubfolderFilter => FolderTree.Any(HasCheckedDescendant);

    private ScopeSelectionPersistence? selectionPersist;

    private ScopeSelectionPersistence SelectionPersist => selectionPersist ??= new ScopeSelectionPersistence(
        () => ArchivePath,
        () => "iphone_restore",
        () => string.IsNullOrWhiteSpace(DeviceUdid) ? (DeviceModel ?? "iphone") : DeviceUdid,
        () => FolderTree);

    private static bool HasCheckedDescendant(SubfolderNodeViewModel node) =>
        node.IsChecked == true || node.Children.Any(HasCheckedDescendant);

    [ObservableProperty]
    private bool includeUndatedFiles = true;

    partial void OnIncludeUndatedFilesChanged(bool value) => RecalculateScopeSummary();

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

    // --- Export State ---
    [ObservableProperty]
    private bool isExporting;

    partial void OnIsExportingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSyncStep2Panel));
        OnPropertyChanged(nameof(IsConfigEditable));
    }

    public bool IsConfigEditable => !IsExporting;

    [ObservableProperty]
    private bool hasExported;

    partial void OnHasExportedChanged(bool value) => OnPropertyChanged(nameof(ShowSyncStep2Panel));

    public bool ShowSyncStep2Panel => HasExported && !IsExporting;

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private string progressText = App.GetString("MsgReady", "准备就绪");

    private readonly StickyText progressSticky = new();

    [ObservableProperty]
    private int copiedCount;

    [ObservableProperty]
    private int remainingFilesCount;

    [ObservableProperty]
    private string speedText = "--";

    public double SpeedBytesPerSecond { get; private set; }

    [ObservableProperty]
    private int skippedCount;

    [ObservableProperty]
    private int deletedCount;

    [ObservableProperty]
    private int failedCount;

    [ObservableProperty]
    private string transferredSizeText = "0 B";

    // Confirmation Modal State
    [ObservableProperty]
    private bool isModalOpen;

    [ObservableProperty]
    private string modalTitle = string.Empty;

    [ObservableProperty]
    private string modalMessage = string.Empty;

    [ObservableProperty]
    private string modalConfirmText = App.GetString("BtnConfirm", "确定");

    [ObservableProperty]
    private bool modalRiskAcknowledged;

    [ObservableProperty]
    private bool modalRequireRiskAck;

    public bool CanConfirmModal => !ModalRequireRiskAck || ModalRiskAcknowledged;

    partial void OnModalRiskAcknowledgedChanged(bool value) => OnPropertyChanged(nameof(CanConfirmModal));
    partial void OnModalRequireRiskAckChanged(bool value) => OnPropertyChanged(nameof(CanConfirmModal));

    private Action? pendingConfirmAction;
    private Action? pendingCancelAction;

    // Auto-Completion Suggestions State
    public ObservableCollection<MediaPairSuggestion> MissingPairSuggestions { get; } = new();

    [ObservableProperty]
    private bool hasMissingPairSuggestions;

    [ObservableProperty]
    private string missingPairCountText = string.Empty;

    // Preflight Intercept Modal State
    [ObservableProperty]
    private bool isPreflightModalOpen;

    [ObservableProperty]
    private string preflightTitle = string.Empty;

    [ObservableProperty]
    private string preflightMessage = string.Empty;

    private PreflightCheckResult? pendingPreflightResult;

    public ObservableCollection<string> LogEntries { get; } = new()
    {
        "[INFO] 恢复到 iPhone (Apple Devices 官方同步) 模块已准备就绪。",
        "[INFO] 导出的物理文件将保存在专有同步目录中，可直接在 Apple Devices 软件中一键同步。",
    };

    public string EffectiveSyncFolder =>
        IPhoneSyncScopeService.BuildEffectiveSyncFolder(ArchivePath, CustomSyncFolder, stickyFolderName, DeviceModel);

    public bool IsYearMonthMode
    {
        get => AlbumMode == IPhoneAlbumMode.YearMonth;
        set
        {
            if (value && AlbumMode != IPhoneAlbumMode.YearMonth)
            {
                RequestAlbumModeChange(IPhoneAlbumMode.YearMonth);
            }
        }
    }

    public bool IsFlatMode
    {
        get => AlbumMode == IPhoneAlbumMode.Flat;
        set
        {
            if (value && AlbumMode != IPhoneAlbumMode.Flat)
            {
                RequestAlbumModeChange(IPhoneAlbumMode.Flat);
            }
        }
    }

    partial void OnArchivePathChanged(string value)
    {
        HasExported = false;
        stickyResolvedForCurrentIdentity = false;
        RefreshStickyFolderName(null);
        LoadFolderTree();
        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
        OnPropertyChanged(nameof(EffectiveSyncFolder));
    }

    partial void OnDeviceModelChanged(string value)
    {
        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
        OnPropertyChanged(nameof(EffectiveSyncFolder));
    }

    public HashSet<string> GetManualSelectionPathsSet()
    {
        try
        {
            return services.ScopeService.GetManualSelectionPaths(ArchivePath, GetDeviceRef());
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public Action? NavigateToSettingsAction { get; set; }

    [RelayCommand]
    private void OpenSettingsTab() => NavigateToSettingsAction?.Invoke();

    public void LoadManualSelectionsFromDb()
    {
        ManualSelectedItems.Clear();
        try
        {
            foreach (IPhoneManualItem item in services.ScopeService.LoadManualSelections(ArchivePath, GetDeviceRef()))
            {
                ManualSelectedItems.Add(new ManualSelectedItemViewModel
                {
                    RelativePath = item.RelativePath,
                    FullPath = item.FullPath,
                    CapturedAt = item.CapturedAt,
                    SizeBytes = item.SizeBytes,
                    SizeText = item.SizeText,
                    IsAutofilled = item.IsAutofilled,
                });
            }
        }
        catch
        {
            // Keep UI responsive if archive journal cannot be read.
        }

        UpdateManualSelectionTexts();
        ManualSelectionsReloaded?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateManualSelectionTexts()
    {
        ManualSelectionCount = ManualSelectedItems.Count;
        OnPropertyChanged(nameof(HasManualSelections));
        OnPropertyChanged(nameof(HasNoManualSelections));
        ManualSelectionCountText = services.Localizer.Format("ScopeManualCountText", "已选择 {0} 项媒体", ManualSelectionCount);
        ManualSelectionModalBtnText = services.Localizer.Format("ScopeViewEditListBtn", "👁️ 查看/编辑清单 ({0})", ManualSelectionCount);
    }

    public void LoadFolderTree()
    {
        SelectionPersist.ReloadTree(ArchivePath, FolderTree, () =>
        {
            OnPropertyChanged(nameof(HasSubfolderFilter));
            RecalculateScopeSummary();
        });
        OnPropertyChanged(nameof(HasSubfolderFilter));
    }

    public void RecalculateScopeSummary()
    {
        try
        {
            DateTime? dateFrom = DateTime.TryParse(ScopeDateFromText, out DateTime df) ? df : null;
            DateTime? dateTo = DateTime.TryParse(ScopeDateToText, out DateTime dt) ? dt : null;
            HashSet<string>? manualPaths = ScopeMode == IPhoneRestoreScopeMode.ManualSelection
                ? ManualSelectedItems.Select(m => m.RelativePath.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;

            IPhoneScopeEstimate est = services.ScopeService.EstimateScope(
                ArchivePath,
                DeviceModel,
                ScopeMode,
                manualPaths,
                BuildScopeFilters(dateFrom, dateTo));

            UndatedCandidateCount = est.UndatedCandidateCount;
            ScopeSummaryText = services.Localizer.Format(est.SummaryKey, est.SummaryFallback, est.SummaryArgs);
        }
        catch
        {
            ScopeSummaryText = services.Localizer.GetString("ScopeSummaryZero", "📊 当前筛选结果: 预计恢复 0 项");
        }
    }

    [ObservableProperty]
    private string notificationMessage = string.Empty;

    public (int added, int ignored) ProcessPickedFiles(IEnumerable<string> rawPaths)
    {
        NotificationMessage = string.Empty;
        IPhoneAutoCompleteSettings autoComplete = services.ConfigStore.LoadAutoCompleteSettings();
        IPhonePickedFilesOutcome outcome = services.ScopeService.ProcessPickedFiles(
            ArchivePath, GetDeviceRef(), rawPaths, autoComplete, services.Localizer);

        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
        NotificationMessage = services.Localizer.Format(outcome.NotificationKey, outcome.NotificationFallback, outcome.NotificationArgs);
        CheckAutoPairSuggestions();
        return (outcome.AddedCount, outcome.IgnoredCount);
    }

    public void CheckAutoPairSuggestions()
    {
        MissingPairSuggestions.Clear();
        HasMissingPairSuggestions = false;
        MissingPairCountText = string.Empty;

        try
        {
            IReadOnlyList<MediaPairSuggestion> suggestions = services.ScopeService.FindMissingPairs(
                ArchivePath,
                ManualSelectedItems.Select(m => m.RelativePath).ToList(),
                services.ConfigStore.LoadAutoCompleteSettings());

            foreach (MediaPairSuggestion sug in suggestions)
            {
                MissingPairSuggestions.Add(sug);
            }

            HasMissingPairSuggestions = MissingPairSuggestions.Count > 0;
            if (HasMissingPairSuggestions)
            {
                MissingPairCountText = services.Localizer.Format("ScopeAutoPairCountText", "🪄 一键补全缺失的配对文件 ({0}项)", MissingPairSuggestions.Count);
            }
        }
        catch
        {
            // Best-effort suggestion lookup.
        }
    }

    [RelayCommand]
    private void AutoFixMissingPairs()
    {
        if (MissingPairSuggestions.Count == 0)
        {
            return;
        }

        int count = MissingPairSuggestions.Count;
        try
        {
            services.ScopeService.AddAutoFixedPairs(ArchivePath, GetDeviceRef(), MissingPairSuggestions.Select(s => s.SelectionKey));
        }
        catch
        {
            // Ignore journal write failure.
        }

        LoadManualSelectionsFromDb();
        RecalculateScopeSummary();
        NotificationMessage = services.Localizer.Format("MsgAutoPairSuccess", "✨ 智能补全成功！自动增加了 {0} 项 Live Photo/侧车配对文件。", count);
        CheckAutoPairSuggestions();
    }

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
    private void PasteFilesFromClipboard()
    {
        string[]? files = services.DialogService.GetClipboardFiles();
        if (files is not null)
        {
            ProcessPickedFiles(files);
        }
        else
        {
            NotificationMessage = services.Localizer.GetString("MsgClipboardNoFiles", "⚠️ 剪贴板中没有可粘贴的文件路径。请在 Windows 资源管理器中复制 (Ctrl+C) 照片后重试。");
        }
    }

    public event EventHandler? ManualSelectionsReloaded;

    public Action? OpenManualModalAction { get; set; }

    [RelayCommand]
    private void OpenManualModal()
    {
        if (OpenManualModalAction is not null)
        {
            OpenManualModalAction();
            return;
        }

        IsManualModalOpen = true;
        _ = LoadThumbnailsForManualItemsAsync();
    }

    [RelayCommand]
    private void CloseManualModal() => IsManualModalOpen = false;

    [RelayCommand]
    private void RemoveManualItem(ManualSelectedItemViewModel item)
    {
        if (item is null)
        {
            return;
        }

        ManualSelectedItems.Remove(item);
        try
        {
            services.ScopeService.RemoveManualSelection(ArchivePath, GetDeviceRef(), item.RelativePath);
        }
        catch
        {
            // Best-effort removal.
        }

        UpdateManualSelectionTexts();
        RecalculateScopeSummary();
    }

    [RelayCommand]
    private void ClearAllManualSelections()
    {
        ManualSelectedItems.Clear();
        try
        {
            services.ScopeService.ClearManualSelections(ArchivePath, GetDeviceRef());
        }
        catch
        {
            // Best-effort clear.
        }

        UpdateManualSelectionTexts();
        RecalculateScopeSummary();
    }

    private async Task LoadThumbnailsForManualItemsAsync()
    {
        var targets = ManualSelectedItems.Where(x => x.ThumbnailImage is null && File.Exists(x.FullPath)).ToList();
        foreach (ManualSelectedItemViewModel item in targets)
        {
            try
            {
                ImageSource? thumb = await SearchViewModel.CreateListThumbnailAsync(item.FullPath, CancellationToken.None)
                    .ConfigureAwait(false);
                if (thumb is not null)
                {
                    await services.Dispatcher.InvokeAsync(() => item.ThumbnailImage = thumb);
                }
            }
            catch
            {
                // Ignore thumbnail decode failure.
            }
        }
    }

    public void RequestAlbumModeChange(IPhoneAlbumMode newMode)
    {
        if (AlbumMode == newMode)
        {
            return;
        }

        ShowConfirmationModal(
            services.Localizer.GetString("MsgAlbumModeWarningTitle", "ℹ️ 确认更改相册组织结构"),
            services.Localizer.GetString("MsgAlbumModeWarningBody", "更改相册结构将重新整理同步文件夹下的目录形态，下一次在 Apple Devices 同步时，iPhone 上的相册分类将会相应重组。是否确认更改？"),
            () =>
            {
                AlbumMode = newMode;
                OnPropertyChanged(nameof(IsYearMonthMode));
                OnPropertyChanged(nameof(IsFlatMode));
                AddLog($"[INFO] 相册建立模式已更改为: {newMode}");
            },
            () =>
            {
                OnPropertyChanged(nameof(IsYearMonthMode));
                OnPropertyChanged(nameof(IsFlatMode));
            });
    }

    public void RequestSyncPathChange(string newPath)
    {
        if (string.Equals(CustomSyncFolder, newPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool hasPreviousSync = HasExported || services.ScopeService.HasPreviousSync(ArchivePath, GetDeviceRef());
        if (hasPreviousSync)
        {
            ShowConfirmationModal(
                services.Localizer.GetString("MsgPathWarningTitle", "⚠️ 高危操作警告：更改 iPhone 同步目录"),
                services.Localizer.GetString("MsgPathWarningBody", "检测到该 iPhone 先前已与原有目录进行过同步。在 Apple Devices 中将同步源切换到新目录后，iPhone 上原先通过电脑同步的所有照片将被系统自动移除（手机本机拍摄的照片不受影响）。目录内的外来文件也会被同步导入手机，请确保目录仅包含希望导入的内容。\n是否确认更改同步路径？"),
                () => OpenMergeChoice(newPath),
                () => { },
                requireRiskAck: true);
        }
        else
        {
            ShowConfirmationModal(
                services.Localizer.GetString("MsgPathChangeFirstTitle", "更改 iPhone 同步目录"),
                services.Localizer.Format("MsgPathChangeFirstBody", "即将把 iPhone 回传目录从默认位置更改为自定义目录：\n{0}\n\n更改后需在 Apple Devices 中重新选定新目录作为同步源。是否确认更改？", newPath),
                () => ApplyNewSyncFolder(newPath, $"[INFO] 用户更改同步目录: {newPath}"),
                () => { });
        }
    }

    private void ApplyNewSyncFolder(string newPath, string logLine)
    {
        CustomSyncFolder = newPath;
        OnPropertyChanged(nameof(EffectiveSyncFolder));
        AddLog(logLine);
    }

    private void ShowConfirmationModal(string title, string message, Action onConfirm, Action? onCancel = null, bool requireRiskAck = false)
    {
        ModalTitle = title;
        ModalMessage = message;
        ModalRequireRiskAck = requireRiskAck;
        ModalRiskAcknowledged = false;
        pendingConfirmAction = onConfirm;
        pendingCancelAction = onCancel;
        IsModalOpen = true;
    }

    [RelayCommand]
    private void ConfirmModal()
    {
        if (ModalRequireRiskAck && !ModalRiskAcknowledged)
        {
            return;
        }

        IsModalOpen = false;
        ModalRequireRiskAck = false;
        ModalRiskAcknowledged = false;
        Action? action = pendingConfirmAction;
        pendingConfirmAction = null;
        pendingCancelAction = null;
        action?.Invoke();
    }

    [RelayCommand]
    private void CancelModal()
    {
        IsModalOpen = false;
        ModalRequireRiskAck = false;
        ModalRiskAcknowledged = false;
        Action? action = pendingCancelAction;
        pendingConfirmAction = null;
        pendingCancelAction = null;
        action?.Invoke();
    }

    // --- Three-choice "carry old files along" dialog ---
    [ObservableProperty]
    private bool isMergeChoiceOpen;

    [ObservableProperty]
    private bool mergeChoiceKeepOld = true;

    partial void OnMergeChoiceKeepOldChanged(bool value) => OnPropertyChanged(nameof(MergeChoiceFresh));

    public bool MergeChoiceFresh
    {
        get => !MergeChoiceKeepOld;
        set
        {
            if (value) MergeChoiceKeepOld = false;
        }
    }

    [ObservableProperty]
    private bool mergeTimingNow = true;

    partial void OnMergeTimingNowChanged(bool value) => OnPropertyChanged(nameof(MergeTimingNextExport));

    public bool MergeTimingNextExport
    {
        get => !MergeTimingNow;
        set
        {
            if (value) MergeTimingNow = false;
        }
    }

    [ObservableProperty]
    private bool isMergeRunning;

    [ObservableProperty]
    private double mergeProgressPercentage;

    [ObservableProperty]
    private string mergeStatusText = string.Empty;

    private string? pendingPathChangeNewFolder;
    private string? pendingPathChangeOldFolder;

    private string GetDeviceKeyValue() =>
        string.IsNullOrWhiteSpace(DeviceUdid) ? DeviceModel : DeviceUdid!;

    private void OpenMergeChoice(string newPath)
    {
        string? oldFolder = services.ScopeService.GetRecordedSyncFolder(ArchivePath, GetDeviceRef());
        if (string.IsNullOrWhiteSpace(oldFolder))
        {
            ApplyNewSyncFolder(newPath, $"[INFO] 用户更改同步目录: {newPath}");
            return;
        }

        pendingPathChangeNewFolder = newPath;
        pendingPathChangeOldFolder = oldFolder;
        MergeChoiceKeepOld = true;
        MergeTimingNow = true;
        ModalMessage = services.Localizer.Format(
            "MsgMergeChoiceBody",
            "检测到旧同步目录仍有内容。\n旧目录：{0}\n新目录：{1}\n\n「带上旧文件」会把旧目录内容并入新目录，手机端相册保持不变（推荐）。\n「重新开始」则新目录仅包含之后导出的内容，手机端旧同步照片将被移除。",
            oldFolder, newPath);
        IsMergeChoiceOpen = true;
    }

    [RelayCommand]
    private void ConfirmMergeChoice()
    {
        IsMergeChoiceOpen = false;
        string? newPath = pendingPathChangeNewFolder;
        string? oldFolder = pendingPathChangeOldFolder;
        pendingPathChangeNewFolder = null;
        pendingPathChangeOldFolder = null;
        if (string.IsNullOrWhiteSpace(newPath))
        {
            return;
        }

        if (!MergeChoiceKeepOld)
        {
            ShowConfirmationModal(
                services.Localizer.GetString("MsgMergeFreshConfirmTitle", "确认不带上旧文件？"),
                services.Localizer.GetString("MsgMergeFreshConfirmBody", "新目录将只包含之后导出的内容，手机端旧同步照片将被移除。\n旧目录文件保留在磁盘上，之后可在「设置 → 内置工具」中合并或清理。是否继续？"),
                () => ApplyNewSyncFolder(newPath, $"[WARN] 用户确认更换同步目录（不带上旧文件）: {newPath}"),
                () => { });
            return;
        }

        ApplyNewSyncFolder(newPath, $"[WARN] 用户确认更换同步目录（带上旧文件）: {newPath}");

        if (MergeTimingNow)
        {
            _ = RunImmediateMergeAsync(oldFolder!, newPath);
        }
        else
        {
            try
            {
                services.ScopeService.RecordPendingSyncFolderMerge(ArchivePath, GetDeviceKeyValue(), oldFolder!, newPath);
                AddLog("[INFO] 已记录待迁移：下次「开始导出」时将自动并入旧同步目录内容。");
            }
            catch (Exception ex)
            {
                AddLog($"[WARN] 记录待迁移失败 ({ex.Message})，可稍后在「设置 → 内置工具」中手动合并。");
            }
        }
    }

    [RelayCommand]
    private void CancelMergeChoice()
    {
        IsMergeChoiceOpen = false;
        pendingPathChangeNewFolder = null;
        pendingPathChangeOldFolder = null;
    }

    private async Task RunImmediateMergeAsync(string oldFolder, string newFolder)
    {
        IsMergeRunning = true;
        MergeProgressPercentage = 0;
        MergeStatusText = services.Localizer.GetString("MsgMergingNow", "正在并入旧同步目录内容…");
        try
        {
            var progress = new Progress<IPhoneSyncFolderMergeProgress>(p =>
            {
                MergeProgressPercentage = p.TotalBytes > 0 ? p.ProcessedBytes * 100.0 / p.TotalBytes : 0;
                MergeStatusText = $"{p.ProcessedFiles} / {p.TotalFiles}  {p.CurrentFile}";
            });

            IPhoneSyncFolderMergeOutcome outcome = await services.SessionService
                .RunImmediateMergeAsync(oldFolder, newFolder, progress, msg => services.Dispatcher.Post(() => AddLog(msg)))
                .ConfigureAwait(true);

            if (outcome.Succeeded)
            {
                MergeProgressPercentage = 100;
                MergeStatusText = services.Localizer.Format(
                    "FmtMergeDone",
                    "合并完成：复制 {0} 项，已存在 {1} 项，失败 {2} 项",
                    outcome.CopiedCount, outcome.SkippedCount, outcome.FailedCount);
                AddLog($"[SUCCESS] 旧同步目录已并入新目录（复制 {outcome.CopiedCount}，已存在 {outcome.SkippedCount}，失败 {outcome.FailedCount}）。");
                await Task.Delay(900);
            }
            else
            {
                AddLog($"[ERROR] ❌ 合并旧同步目录失败: {outcome.ErrorMessage}");
            }
        }
        finally
        {
            IsMergeRunning = false;
        }
    }

    [RelayCommand]
    private void FixPreflightAndProceed()
    {
        IsPreflightModalOpen = false;
        if (pendingPreflightResult is not null)
        {
            try
            {
                IPhoneAutoCompleteSettings cfg = services.ConfigStore.LoadAutoCompleteSettings();
                IReadOnlyList<MediaPairSuggestion> suggestions = services.ScopeService.FindMissingPairs(
                    ArchivePath,
                    ManualSelectedItems.Select(m => m.RelativePath).ToList(),
                    new IPhoneAutoCompleteSettings(LivePhotoPair: true, AaeSidecar: true, cfg.RawJpg));

                if (suggestions.Count > 0)
                {
                    services.ScopeService.AddAutoFixedPairs(ArchivePath, GetDeviceRef(), suggestions.Select(s => s.SelectionKey));
                    LoadManualSelectionsFromDb();
                    RecalculateScopeSummary();
                }
            }
            catch
            {
                // Best-effort preflight auto-fix.
            }
        }

        pendingPreflightResult = null;
        _ = ExecuteStartExportInternalAsync();
    }

    [RelayCommand]
    private void IgnorePreflightAndProceed()
    {
        IsPreflightModalOpen = false;
        pendingPreflightResult = null;
        _ = ExecuteStartExportInternalAsync();
    }

    [RelayCommand]
    private void CancelPreflightModal()
    {
        IsPreflightModalOpen = false;
        pendingPreflightResult = null;
        IsExporting = false;
    }

    [RelayCommand]
    private async Task StartExportAsync()
    {
        if (services.UpdateWorkGate.IsInstalling)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ArchivePath) || !Directory.Exists(ArchivePath))
        {
            services.DialogService.ShowWarning(
                services.Localizer.GetString("MsgDirNotExist", "归档目录不存在，请先选择有效的备份目标路径。"),
                services.Localizer.GetString("AppTitle", "PicHarbor"));
            return;
        }

        try
        {
            DateTime? dateFrom = DateTime.TryParse(ScopeDateFromText, out DateTime df) ? df : null;
            DateTime? dateTo = DateTime.TryParse(ScopeDateToText, out DateTime dt) ? dt : null;
            HashSet<string>? manualSelectedPaths = ScopeMode == IPhoneRestoreScopeMode.ManualSelection
                ? ManualSelectedItems.Select(m => m.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;

            var configCheck = new IPhoneExportConfig
            {
                DeviceModel = DeviceModel,
                ScopeMode = ScopeMode,
                ManualSelectedPaths = manualSelectedPaths,
                Filters = BuildScopeFilters(dateFrom, dateTo),
            };

            PreflightCheckResult preflightResult = services.ScopeService.RunPreflightCheck(ArchivePath, configCheck);
            if (!preflightResult.IsSuccess)
            {
                pendingPreflightResult = preflightResult;
                PreflightTitle = services.Localizer.GetString("TitlePreflightIntercept", "⚠️ 恢复完整性校验拦截");
                PreflightMessage = IPhoneSyncScopeService.FormatPreflightMessage(preflightResult, services.Localizer);
                IsPreflightModalOpen = true;
                return;
            }
        }
        catch
        {
            // Proceed if preflight check itself cannot read archive.
        }

        await ExecuteStartExportInternalAsync();
    }

    private async Task ExecuteStartExportInternalAsync()
    {
        IsExporting = true;
        ProgressValue = 0;
        ProgressText = progressSticky.Set("MsgCalculating", "计算中...");
        CopiedCount = 0;
        SkippedCount = 0;
        DeletedCount = 0;
        FailedCount = 0;

        DateTime? dateFrom = DateTime.TryParse(ScopeDateFromText, out DateTime df) ? df : null;
        DateTime? dateTo = DateTime.TryParse(ScopeDateToText, out DateTime dt) ? dt : null;
        HashSet<string>? manualSelectedPaths = ScopeMode == IPhoneRestoreScopeMode.ManualSelection
            ? ManualSelectedItems.Select(m => m.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        var config = new IPhoneExportConfig
        {
            DeviceModel = ResolveSyncFolderDeviceName(),
            DeviceUdid = DeviceUdid,
            CustomSyncFolder = string.IsNullOrWhiteSpace(CustomSyncFolder) ? null : CustomSyncFolder,
            AlbumMode = AlbumMode,
            ScopeMode = ScopeMode,
            ManualSelectedPaths = manualSelectedPaths,
            Filters = BuildScopeFilters(dateFrom, dateTo),
        };

        var sink = new ExportSink(this);
        try
        {
            IPhoneExportOutcome outcome = await services.SessionService
                .RunExportAsync(ArchivePath, GetDeviceKeyValue(), config, PauseGate, sink)
                .ConfigureAwait(true);

            switch (outcome.Kind)
            {
                case IPhoneExportOutcomeKind.Completed:
                    DeletedCount = outcome.DeletedCount;
                    HasExported = true;
                    ProgressValue = 100;
                    ProgressText = progressSticky.Set("MsgBackupCompleted", "整理完成");
                    break;

                case IPhoneExportOutcomeKind.Cancelled:
                    ProgressText = progressSticky.Set("MsgSyncCancelled", "同步已取消");
                    break;

                case IPhoneExportOutcomeKind.Failed:
                    ProgressText = progressSticky.Set("SyncErrorShort", "出错");
                    break;
            }
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    private void CancelExport() => services.SessionService.RequestCancel();

    [RelayCommand]
    private void BrowseSyncFolder()
    {
        string initialDir = Directory.Exists(EffectiveSyncFolder) ? EffectiveSyncFolder : ArchivePath;
        string? folder = services.DialogService.PickSyncFolder(
            services.Localizer.GetString("IPhoneSyncBrowseTitle", "选择 iPhone 专用同步目录"),
            initialDir);
        if (folder is not null)
        {
            RequestSyncPathChange(folder);
        }
    }

    [RelayCommand]
    private void OpenAppleDevices() => services.DialogService.LaunchAppleDevices(AddLog);

    [RelayCommand]
    private void OpenSyncFolder() => services.DialogService.OpenSyncFolder(EffectiveSyncFolder, AddLog);

    private void AddLog(string log) =>
        LogEntries.Add($"[{services.TimeProvider.GetLocalNow():HH:mm:ss}] {log}");

    public void OnLanguageChanged()
    {
        if (!IsExporting && progressSticky.HasValue)
        {
            ProgressText = progressSticky.Current;
        }

        ModalConfirmText = services.Localizer.GetString("BtnConfirm", "确定");
        UpdateManualSelectionTexts();
        OnPropertyChanged(nameof(UndatedHintText));
        RecalculateScopeSummary();
    }

    private sealed class ExportSink(IPhoneSyncViewModel vm) : IIPhoneExportSink
    {
        public void OnLog(string message) =>
            vm.services.Dispatcher.Post(() => vm.AddLog(message));

        public void OnPendingMergeProgress(double percent, string text) =>
            vm.services.Dispatcher.Post(() =>
            {
                vm.ProgressValue = percent;
                vm.ProgressText = text;
            });

        public void OnExportProgress(IPhoneExportProgressView p) =>
            vm.services.Dispatcher.Post(() =>
            {
                vm.ProgressValue = p.ProgressPercent;
                vm.ProgressText = p.ProgressText;
                vm.CopiedCount = p.CopiedCount;
                vm.SkippedCount = p.SkippedCount;
                vm.FailedCount = p.FailedCount;
                vm.RemainingFilesCount = p.RemainingFilesCount;
                vm.SpeedBytesPerSecond = p.SpeedBytesPerSecond;
                vm.SpeedText = p.SpeedText;
                vm.TransferredSizeText = p.TransferredSizeText;
            });
    }
}
