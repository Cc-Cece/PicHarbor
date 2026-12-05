using System.Collections.Concurrent;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Android;
using PicHarbor.Core.Errors;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Platform;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Tasks;

public sealed record TaskOperationResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    ServerTaskStatus? Task = null);

public sealed record TaskItemsSnapshot(
    string TaskId,
    ServerTaskKind Kind,
    ServerTaskState State,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<TaskTransferItem> Items);

/// <summary>
/// Server-side in-memory task coordinator delegating execution to <see cref="AndroidBackupOrchestrator"/>
/// and <see cref="IGooglePhotosEngine"/> from <c>PicHarbor.AppServices</c>.
/// Enforces one active task per <see cref="ServerTaskKind"/> and restricts all writes to registered library roots.
/// </summary>
public sealed class ServerTaskManager : IDisposable
{
    private sealed class ManagedTask
    {
        public required string TaskId { get; init; }
        public required ServerTaskKind Kind { get; init; }
        public required string LibraryId { get; init; }
        public required DateTimeOffset StartedAt { get; init; }
        public required TransferPauseGate PauseGate { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public required bool SupportsPause { get; init; }
        public IDisposable? SleepGuard { get; set; }
        public object SyncLock { get; } = new();
        public ServerTaskState State { get; set; } = ServerTaskState.Queued;
        public DateTimeOffset? FinishedAt { get; set; }
        public int PlannedCount { get; set; }
        public int CompletedCount { get; set; }
        public int CopiedCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public long TotalBytes { get; set; }
        public long BytesTransferred { get; set; }
        public double SpeedBytesPerSecond { get; set; }
        public string? CurrentItem { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
        public string? Phase { get; set; }
        public List<TaskTransferItem> Items { get; } = new();

        public ServerTaskStatus Snapshot()
        {
            lock (SyncLock)
            {
                return new ServerTaskStatus(
                    TaskId,
                    Kind,
                    State,
                    LibraryId,
                    StartedAt,
                    FinishedAt,
                    PlannedCount,
                    CompletedCount,
                    CopiedCount,
                    SkippedCount,
                    FailedCount,
                    TotalBytes,
                    BytesTransferred,
                    CurrentItem,
                    ErrorCode,
                    ErrorMessage,
                    SpeedBytesPerSecond,
                    SupportsPause,
                    Phase);
            }
        }
    }

    public const long DefaultMinFreeBytesForBackup = 512L * 1024 * 1024;

    private readonly LibraryRootRegistry libraryRegistry;
    private readonly AndroidBackupOrchestrator androidOrchestrator;
    private readonly IGooglePhotosEngine googlePhotosEngine;
    private readonly IIPhoneBackupRunner iphoneBackupRunner;
    private readonly IIPhoneSyncRunner iphoneSyncRunner;
    private readonly IAndroidSyncRunner androidSyncRunner;
    private readonly TaskProgressHub progressHub;
    private readonly GooglePhotosCredentialStore? googlePhotosCredentialStore;
    private readonly ServerSettingsStore? settingsStore;
    private readonly ServerRemoteService? remoteService;
    private readonly TimeProvider timeProvider;
    private readonly long minFreeBytesForBackup;

    private readonly ConcurrentDictionary<string, ManagedTask> tasks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<ServerTaskKind, string> activeByKind = new();

    public ServerTaskManager(
        LibraryRootRegistry libraryRegistry,
        AndroidBackupOrchestrator androidOrchestrator,
        IGooglePhotosEngine googlePhotosEngine,
        IIPhoneBackupRunner iphoneBackupRunner,
        TaskProgressHub progressHub,
        GooglePhotosCredentialStore? googlePhotosCredentialStore = null,
        ServerSettingsStore? settingsStore = null,
        TimeProvider? timeProvider = null,
        long minFreeBytesForBackup = DefaultMinFreeBytesForBackup,
        IIPhoneSyncRunner? iphoneSyncRunner = null,
        IAndroidSyncRunner? androidSyncRunner = null,
        ServerRemoteService? remoteService = null)
    {
        this.libraryRegistry = libraryRegistry;
        this.androidOrchestrator = androidOrchestrator;
        this.googlePhotosEngine = googlePhotosEngine;
        this.iphoneBackupRunner = iphoneBackupRunner;
        this.iphoneSyncRunner = iphoneSyncRunner ?? new CoreIPhoneSyncRunner();
        this.androidSyncRunner = androidSyncRunner ?? new CoreAndroidSyncRunner();
        this.progressHub = progressHub;
        this.googlePhotosCredentialStore = googlePhotosCredentialStore;
        this.settingsStore = settingsStore;
        this.remoteService = remoteService;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.minFreeBytesForBackup = minFreeBytesForBackup;
    }

    public IReadOnlyList<ServerTaskStatus> ListTasks() =>
        tasks.Values
            .OrderByDescending(t => t.StartedAt)
            .Select(t => t.Snapshot())
            .ToList();

    public ServerTaskStatus? GetTask(string taskId) =>
        tasks.TryGetValue(taskId, out ManagedTask? task) ? task.Snapshot() : null;

    /// <summary>Upserts an externally-driven task (e.g. wireless LinkHost transfer) and broadcasts progress to WebSocket clients.</summary>
    public void UpsertExternalTask(ServerTaskStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ManagedTask managed = tasks.GetOrAdd(status.TaskId, _ => new ManagedTask
        {
            TaskId = status.TaskId,
            Kind = status.Kind,
            LibraryId = status.LibraryId,
            StartedAt = status.StartedAt,
            PauseGate = new TransferPauseGate(),
            Cts = new CancellationTokenSource(),
            SupportsPause = status.SupportsPause
        });

        lock (managed.SyncLock)
        {
            managed.State = status.State;
            managed.FinishedAt = status.FinishedAt;
            managed.PlannedCount = status.PlannedCount;
            managed.CompletedCount = status.CompletedCount;
            managed.CopiedCount = status.CopiedCount;
            managed.SkippedCount = status.SkippedCount;
            managed.FailedCount = status.FailedCount;
            managed.TotalBytes = status.TotalBytes;
            managed.BytesTransferred = status.BytesTransferred;
            managed.SpeedBytesPerSecond = status.SpeedBytesPerSecond;
            managed.CurrentItem = status.CurrentItem;
            managed.ErrorCode = status.ErrorCode;
            managed.ErrorMessage = status.ErrorMessage;
            managed.Phase = status.Phase;
        }

        if (status.State is ServerTaskState.Queued or ServerTaskState.Running or ServerTaskState.Paused)
        {
            activeByKind[status.Kind] = status.TaskId;
        }
        else if (activeByKind.TryGetValue(status.Kind, out string? currentId) && currentId == status.TaskId)
        {
            activeByKind.TryRemove(status.Kind, out _);
        }

        PublishEvent(managed);
    }

    public TaskItemsSnapshot? GetTaskItems(string taskId, string? statusFilter = null)
    {
        if (!tasks.TryGetValue(taskId, out ManagedTask? managed))
        {
            return null;
        }

        string? normalizedFilter = string.IsNullOrWhiteSpace(statusFilter) ||
                                   string.Equals(statusFilter.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            ? null
            : statusFilter.Trim().ToLowerInvariant();

        lock (managed.SyncLock)
        {
            List<TaskTransferItem> filtered = normalizedFilter is null
                ? new List<TaskTransferItem>(managed.Items)
                : managed.Items.Where(i => string.Equals(i.Status, normalizedFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            return new TaskItemsSnapshot(
                managed.TaskId,
                managed.Kind,
                managed.State,
                managed.CopiedCount,
                managed.SkippedCount,
                managed.FailedCount,
                filtered);
        }
    }

    public TaskOperationResult StartAndroidBackup(StartAndroidBackupRequest request)
    {
        if (!TryResolveTargetRoot(request.LibraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }

        if (HasInsufficientSpace(root!))
        {
            return Fail(
                StatusCodes.Status400BadRequest,
                "INSUFFICIENT_PRIMARY_SPACE",
                $"Target archive root '{root!.Name}' has insufficient free space. Switch the primary root in Settings and retry.");
        }

        if (string.IsNullOrWhiteSpace(request.Host) || request.Port is < 1 or > 65535)
        {
            return Fail(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A valid FTP host and port (1-65535) are required.");
        }

        if (request.SelectedAlbumPaths is null || request.SelectedAlbumPaths.Count == 0)
        {
            return Fail(StatusCodes.Status400BadRequest, "NO_ALBUMS_SELECTED", "At least one album path must be selected.");
        }

        string? validatedSubdir = null;
        if (!string.IsNullOrWhiteSpace(request.DeviceSubdir))
        {
            if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, request.DeviceSubdir, out _))
            {
                return Fail(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Device subdirectory escapes the registered library root.");
            }

            validatedSubdir = request.DeviceSubdir.Trim();
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.AndroidBackup, root!.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "An Android backup task is already running.");
        }

        ServerPreferences prefs = settingsStore?.Snapshot().Preferences ?? new ServerPreferences();
        bool groupByDevice = request.GroupByDevice ?? prefs.GroupMediaByDevice;
        string effectiveModel = string.IsNullOrWhiteSpace(request.DeviceModel) ? "Android" : request.DeviceModel.Trim();
        string effectiveSubdir = validatedSubdir
            ?? (groupByDevice ? LibraryStorageService.SanitizeDeviceFolderName(effectiveModel, "Android") : "");
        string effectiveScheme = !string.IsNullOrWhiteSpace(request.OrganizeScheme)
            ? request.OrganizeScheme.Trim()
            : prefs.OrganizeScheme;
        string trimmedHost = request.Host.Trim();
        string effectivePassword = !string.IsNullOrEmpty(request.Password)
            ? request.Password
            : (string.Equals(trimmedHost, prefs.AndroidFtpHost, StringComparison.OrdinalIgnoreCase)
                ? settingsStore?.GetAndroidFtpPassword() ?? ""
                : "");

        var backupRequest = new AndroidBackupRequest(
            Endpoint: new AndroidFtpEndpoint(trimmedHost, request.Port, request.Username ?? prefs.AndroidFtpUser, effectivePassword),
            DeviceId: request.DeviceId ?? "",
            DeviceModel: effectiveModel,
            DestinationPath: root.RootPath,
            DeviceSubdir: effectiveSubdir,
            SelectedSchemeToken: effectiveScheme,
            SelectedAlbumPaths: request.SelectedAlbumPaths,
            FilterOptions: new AndroidBackupFilterOptions
            {
                IncludePhotos = request.IncludePhotos,
                IncludeVideos = request.IncludeVideos,
                IncludeScreenshots = request.IncludeScreenshots,
                IncludeHeic = request.IncludeHeic,
                IgnoreSmallImages = request.IgnoreSmallImages,
                MinFileSizeBytes = Math.Clamp(request.MinImageKb, 10, 1024) * 1024L
            },
            DateFrom: request.DateFrom?.LocalDateTime.Date,
            DateTo: request.DateTo?.LocalDateTime.Date);

        PublishEvent(managed);
        _ = Task.Run(() => RunAndroidBackupAsync(managed, backupRequest));

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartGooglePhotosSync(StartGooglePhotosSyncRequest request)
    {
        if (!TryResolveTargetRoot(request.LibraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }

        if (request.TargetRelativePaths is { Count: > 0 })
        {
            foreach (string rel in request.TargetRelativePaths)
            {
                if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, rel, out _))
                {
                    return Fail(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Target relative path escapes the registered library root.");
                }
            }
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.GooglePhotosSync, root!.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "A Google Photos sync task is already running.");
        }

        GooglePhotosCredentialSnapshot? persistedCreds = googlePhotosCredentialStore?.GetSnapshot();
        string effectiveAuthData = !string.IsNullOrWhiteSpace(request.AuthData)
            ? request.AuthData.Trim()
            : persistedCreds?.AuthData ?? "";
        string effectiveProxy = request.Proxy is not null
            ? request.Proxy.Trim()
            : persistedCreds?.Proxy ?? "";

        GooglePhotosScopeMode scopeMode = GooglePhotosEndpoints.ParseScopeMode(
            request.ScopeMode,
            request.TargetRelativePaths,
            request.CustomTargetPath);
        GooglePhotosAlbumMode albumMode = GooglePhotosEndpoints.ParseAlbumMode(request.AlbumMode);

        bool hasOverlayFilters = request.SelectedSubfolders is { Count: > 0 }
            || request.DateFrom.HasValue
            || request.DateTo.HasValue;

        var config = new GooglePhotosSyncConfig
        {
            AuthMethod = GooglePhotosAuthMethod.AndroidAuthData,
            AuthData = effectiveAuthData,
            Proxy = effectiveProxy,
            Threads = Math.Clamp(request.Threads, 1, 16),
            TimeoutSeconds = Math.Clamp(request.TimeoutSeconds, 10, 600),
            UnlimitedQuality = request.UnlimitedQuality,
            StorageSaver = request.StorageSaver,
            SkipExistingFilenames = request.SkipExistingFilenames,
            ScopeMode = scopeMode,
            CustomTargetPath = string.IsNullOrWhiteSpace(request.CustomTargetPath) ? null : request.CustomTargetPath.Trim(),
            AlbumMode = albumMode,
            CustomAlbumName = string.IsNullOrWhiteSpace(request.CustomAlbumName) ? null : request.CustomAlbumName.Trim(),
            ManualSelectedPaths = request.TargetRelativePaths is { Count: > 0 }
                ? new HashSet<string>(request.TargetRelativePaths, StringComparer.OrdinalIgnoreCase)
                : null,
            SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                : null,
            Filters = hasOverlayFilters
                ? new ScopeFilterSet
                {
                    SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                        ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                        : null,
                    DateFrom = request.DateFrom?.LocalDateTime.Date,
                    DateTo = request.DateTo?.LocalDateTime.Date
                }
                : null
        };

        PublishEvent(managed);
        _ = Task.Run(() => RunGooglePhotosSyncAsync(managed, root.RootPath, config));

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartIPhoneBackup(StartIPhoneBackupRequest request)
    {
        if (!TryResolveTargetRoot(request.LibraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }

        if (HasInsufficientSpace(root!))
        {
            return Fail(
                StatusCodes.Status400BadRequest,
                "INSUFFICIENT_PRIMARY_SPACE",
                $"Target archive root '{root!.Name}' has insufficient free space. Switch the primary root in Settings and retry.");
        }

        string? validatedSubdir = null;
        if (!string.IsNullOrWhiteSpace(request.DeviceSubdir))
        {
            if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, request.DeviceSubdir, out _))
            {
                return Fail(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Device subdirectory escapes the registered library root.");
            }

            validatedSubdir = request.DeviceSubdir.Trim();
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.IPhoneBackup, root!.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "An iPhone backup task is already running.");
        }

        ServerPreferences prefs = settingsStore?.Snapshot().Preferences ?? new ServerPreferences();
        string effectiveScheme = !string.IsNullOrWhiteSpace(request.OrganizeScheme)
            ? request.OrganizeScheme.Trim()
            : prefs.OrganizeScheme;
        bool groupByDevice = request.GroupByDevice ?? prefs.GroupMediaByDevice;

        var executionRequest = new IPhoneBackupExecutionRequest(
            DestinationPath: root.RootPath,
            DeviceSubdir: validatedSubdir,
            OrganizeScheme: effectiveScheme,
            GroupByDevice: groupByDevice,
            ScopeMode: request.ScopeMode,
            DateFrom: request.DateFrom,
            DateTo: request.DateTo,
            SelectedSubfolders: request.SelectedSubfolders,
            TargetRelativePaths: request.TargetRelativePaths,
            IncludeUndated: request.IncludeUndated,
            OnItemCompleted: item => RecordItem(managed, item));

        PublishEvent(managed);
        _ = Task.Run(() => RunIPhoneBackupAsync(managed, executionRequest));

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartIPhoneSync(StartIPhoneSyncRequest request)
    {
        if (!TryResolveTargetRoot(request.LibraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }

        if (request.TargetRelativePaths is { Count: > 0 })
        {
            foreach (string rel in request.TargetRelativePaths)
            {
                if (!rel.StartsWith("#media/", StringComparison.Ordinal)
                    && !SafePathGuard.TryResolveInsideRoot(root!.RootPath, rel, out _))
                {
                    return Fail(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Target relative path escapes the registered library root.");
                }
            }
        }

        string? customSyncFolder = null;
        if (!string.IsNullOrWhiteSpace(request.CustomSyncFolder))
        {
            string trimmed = request.CustomSyncFolder.Trim();
            if (!Path.IsPathFullyQualified(trimmed))
            {
                return Fail(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Custom sync folder must be an absolute path.");
            }

            customSyncFolder = trimmed;
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.IPhoneSync, root!.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "An iPhone sync task is already running.");
        }

        IPhoneRestoreScopeMode scopeMode = ParseRestoreScopeMode(request.ScopeMode, request.TargetRelativePaths);
        IPhoneAlbumMode albumMode = string.Equals(request.AlbumMode?.Trim(), "flat", StringComparison.OrdinalIgnoreCase)
            ? IPhoneAlbumMode.Flat
            : IPhoneAlbumMode.YearMonth;

        bool hasOverlayFilters = request.SelectedSubfolders is { Count: > 0 }
            || request.DateFrom.HasValue
            || request.DateTo.HasValue;

        var config = new IPhoneExportConfig
        {
            DeviceModel = string.IsNullOrWhiteSpace(request.DeviceModel) ? "iPhone" : request.DeviceModel.Trim(),
            DeviceUdid = string.IsNullOrWhiteSpace(request.DeviceUdid) ? null : request.DeviceUdid.Trim(),
            CustomSyncFolder = customSyncFolder,
            AlbumMode = albumMode,
            ScopeMode = scopeMode,
            ManualSelectedPaths = request.TargetRelativePaths is { Count: > 0 }
                ? new HashSet<string>(request.TargetRelativePaths, StringComparer.OrdinalIgnoreCase)
                : null,
            SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                : null,
            Filters = hasOverlayFilters
                ? new ScopeFilterSet
                {
                    SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                        ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                        : null,
                    DateFrom = request.DateFrom?.LocalDateTime.Date,
                    DateTo = request.DateTo?.LocalDateTime.Date
                }
                : null
        };

        PublishEvent(managed);
        _ = Task.Run(() => RunIPhoneSyncAsync(managed, root.RootPath, config));

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartAndroidSync(StartAndroidSyncRequest request)
    {
        if (!TryResolveTargetRoot(request.LibraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }

        ServerPreferences prefs = settingsStore?.Snapshot().Preferences ?? new ServerPreferences();
        string effectiveHost = !string.IsNullOrWhiteSpace(request.Host)
            ? request.Host.Trim()
            : prefs.AndroidFtpHost?.Trim() ?? "";
        int effectivePort = request.Port is >= 1 and <= 65535
            ? request.Port
            : prefs.AndroidFtpPort;

        if (string.IsNullOrWhiteSpace(effectiveHost) || effectivePort is < 1 or > 65535)
        {
            return Fail(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "A valid FTP host and port (1-65535) are required.");
        }

        if (request.TargetRelativePaths is { Count: > 0 })
        {
            foreach (string rel in request.TargetRelativePaths)
            {
                if (!rel.StartsWith("#media/", StringComparison.Ordinal)
                    && !SafePathGuard.TryResolveInsideRoot(root!.RootPath, rel, out _))
                {
                    return Fail(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Target relative path escapes the registered library root.");
                }
            }
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.AndroidSync, root!.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "An Android sync task is already running.");
        }

        string effectiveUser = !string.IsNullOrWhiteSpace(request.Username)
            ? request.Username.Trim()
            : (string.IsNullOrWhiteSpace(prefs.AndroidFtpUser) ? "anonymous" : prefs.AndroidFtpUser);
        string effectivePassword = !string.IsNullOrEmpty(request.Password)
            ? request.Password
            : (string.Equals(effectiveHost, prefs.AndroidFtpHost, StringComparison.OrdinalIgnoreCase)
                ? settingsStore?.GetAndroidFtpPassword() ?? ""
                : "");

        IPhoneRestoreScopeMode scopeMode = ParseRestoreScopeMode(request.ScopeMode, request.TargetRelativePaths);
        AndroidRestoreMode restoreMode = string.Equals(request.RestoreMode?.Trim(), "historical", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.RestoreMode?.Trim(), "historicalincremental", StringComparison.OrdinalIgnoreCase)
            ? AndroidRestoreMode.HistoricalIncremental
            : AndroidRestoreMode.Default;

        bool hasOverlayFilters = request.SelectedSubfolders is { Count: > 0 }
            || request.DateFrom.HasValue
            || request.DateTo.HasValue;

        var config = new AndroidSyncConfig
        {
            FtpHost = effectiveHost,
            FtpPort = effectivePort,
            FtpUser = effectiveUser,
            FtpPassword = effectivePassword,
            RemoteTargetDir = string.IsNullOrWhiteSpace(request.RemoteTargetDir)
                ? AndroidRemoteLayout.RootDirectory
                : request.RemoteTargetDir.Trim(),
            ConfiguredDeviceId = request.DeviceId?.Trim() ?? "",
            RestoreMode = restoreMode,
            ScopeMode = scopeMode,
            ManualSelectedPaths = request.TargetRelativePaths is { Count: > 0 }
                ? new HashSet<string>(request.TargetRelativePaths, StringComparer.OrdinalIgnoreCase)
                : null,
            SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                : null,
            Filters = hasOverlayFilters
                ? new ScopeFilterSet
                {
                    SelectedSubfolders = request.SelectedSubfolders is { Count: > 0 }
                        ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                        : null,
                    DateFrom = request.DateFrom?.LocalDateTime.Date,
                    DateTo = request.DateTo?.LocalDateTime.Date
                }
                : null
        };

        PublishEvent(managed);
        _ = Task.Run(() => RunAndroidSyncAsync(managed, root.RootPath, config, request.ConfirmIdentityMismatch));

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult PauseTask(string taskId)
    {
        if (!tasks.TryGetValue(taskId, out ManagedTask? managed))
        {
            return Fail(StatusCodes.Status404NotFound, "TASK_NOT_FOUND", $"Task '{taskId}' not found.");
        }

        lock (managed.SyncLock)
        {
            if (!managed.SupportsPause)
            {
                return Fail(StatusCodes.Status409Conflict, "PAUSE_NOT_SUPPORTED", "This task type does not support pausing.");
            }

            if (managed.State != ServerTaskState.Running)
            {
                return Fail(StatusCodes.Status409Conflict, "TASK_NOT_RUNNING", "Only a running task can be paused.");
            }

            managed.PauseGate.Pause();
            managed.State = ServerTaskState.Paused;
            managed.SpeedBytesPerSecond = 0;
        }

        PublishEvent(managed);
        return new TaskOperationResult(true, StatusCodes.Status200OK, Task: managed.Snapshot());
    }

    public TaskOperationResult ResumeTask(string taskId)
    {
        if (!tasks.TryGetValue(taskId, out ManagedTask? managed))
        {
            return Fail(StatusCodes.Status404NotFound, "TASK_NOT_FOUND", $"Task '{taskId}' not found.");
        }

        lock (managed.SyncLock)
        {
            if (managed.State != ServerTaskState.Paused)
            {
                return Fail(StatusCodes.Status409Conflict, "TASK_NOT_PAUSED", "Only a paused task can be resumed.");
            }

            managed.PauseGate.Resume();
            managed.State = ServerTaskState.Running;
        }

        PublishEvent(managed);
        return new TaskOperationResult(true, StatusCodes.Status200OK, Task: managed.Snapshot());
    }

    public TaskOperationResult CancelTask(string taskId)
    {
        if (!tasks.TryGetValue(taskId, out ManagedTask? managed))
        {
            return Fail(StatusCodes.Status404NotFound, "TASK_NOT_FOUND", $"Task '{taskId}' not found.");
        }

        lock (managed.SyncLock)
        {
            if (managed.State is ServerTaskState.Completed or ServerTaskState.Cancelled or ServerTaskState.Failed)
            {
                return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_FINISHED", "Task has already finished.");
            }

            managed.PauseGate.Resume();
            managed.Cts.Cancel();
        }

        return new TaskOperationResult(true, StatusCodes.Status200OK, Task: managed.Snapshot());
    }

    public TaskOperationResult StartLibraryCheck(string? libraryId, bool deep = false)
    {
        if (!TryResolveTargetRoot(libraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }
        if (root!.IsInaccessible)
        {
            return Fail(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.LibraryCheck, root.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "A library check task is already running.");
        }

        lock (managed.SyncLock)
        {
            managed.Phase = "verifying";
        }
        PublishEvent(managed);
        _ = Task.Run(async () =>
        {
            try
            {
                var catalog = new LibraryCatalog(root.RootPath);
                long lastPublishTick = 0;
                LibraryCheckPhase lastPhase = LibraryCheckPhase.Verifying;
                var result = await new LibraryMaintenanceService().CheckAsync(catalog, deep, progress =>
                {
                    long now = Environment.TickCount64;
                    bool phaseChanged = progress.Phase != lastPhase;
                    if (!phaseChanged && progress.ProcessedFiles < progress.TotalFiles && now - lastPublishTick < 250) return;
                    lastPublishTick = now;
                    lastPhase = progress.Phase;
                    string phaseToken = progress.Phase switch
                    {
                        LibraryCheckPhase.Recycling => "recycling",
                        LibraryCheckPhase.Purging => "purging",
                        _ => "verifying",
                    };
                    lock (managed.SyncLock)
                    {
                        managed.Phase = phaseToken;
                        managed.CompletedCount = progress.ProcessedFiles;
                        managed.PlannedCount = Math.Max(managed.PlannedCount, progress.TotalFiles);
                        managed.BytesTransferred = progress.ProcessedBytes;
                        managed.TotalBytes = progress.TotalBytes;
                    }
                    PublishEvent(managed);
                }, managed.Cts.Token).ConfigureAwait(false);
                lock (managed.SyncLock)
                {
                    managed.PlannedCount = result.Checked;
                    managed.CompletedCount = result.Checked;
                    managed.CopiedCount = result.Recycled;
                    managed.SkippedCount = result.Purged;
                    managed.FailedCount = result.Errors.Count;
                    managed.Phase = null;
                    managed.State = ServerTaskState.Completed;
                    managed.FinishedAt = timeProvider.GetUtcNow();
                }
            }
            catch (OperationCanceledException)
            {
                MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
            }
            catch (Exception ex)
            {
                MarkTerminal(managed, ServerTaskState.Failed, "MAINTENANCE_FAILED", ex.Message);
            }
            finally
            {
                ReleaseActiveSlot(managed);
                PublishEvent(managed);
            }
        });

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartExifSync(string? libraryId, bool syncLastWriteTime, bool syncCreationTime)
    {
        if (!syncLastWriteTime && !syncCreationTime)
        {
            return Fail(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Select at least one timestamp option.");
        }
        if (!TryResolveTargetRoot(libraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }
        if (root!.IsInaccessible)
        {
            return Fail(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.ExifSync, root.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "An EXIF sync task is already running.");
        }

        PublishEvent(managed);
        _ = Task.Run(() =>
        {
            try
            {
                var files = Directory.EnumerateFiles(root.RootPath, "*", SearchOption.AllDirectories)
                    .Where(f => !Path.GetRelativePath(root.RootPath, f).StartsWith(TransferJournal.MetadataFolderName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                lock (managed.SyncLock) { managed.PlannedCount = files.Count; }
                PublishEvent(managed);

                var extractor = new ExifMetadataExtractor();
                int done = 0, updated = 0, skipped = 0, failed = 0;
                foreach (string file in files)
                {
                    managed.Cts.Token.ThrowIfCancellationRequested();
                    string rel = Path.GetRelativePath(root.RootPath, file);
                    MediaMetadata meta = extractor.Extract(file);
                    if (!meta.DateTimeOriginal.HasValue)
                    {
                        skipped++;
                    }
                    else
                    {
                        DateTime target = meta.DateTimeOriginal.Value;
                        try
                        {
                            bool changed = false;
                            if (syncLastWriteTime && Math.Abs((File.GetLastWriteTime(file) - target).TotalSeconds) > 2)
                            {
                                File.SetLastWriteTime(file, target);
                                changed = true;
                            }
                            if (syncCreationTime && Math.Abs((File.GetCreationTime(file) - target).TotalSeconds) > 2)
                            {
                                File.SetCreationTime(file, target);
                                changed = true;
                            }
                            if (changed) updated++; else skipped++;
                        }
                        catch
                        {
                            failed++;
                        }
                    }

                    done++;
                    if (done % 25 == 0 || done == files.Count)
                    {
                        lock (managed.SyncLock)
                        {
                            managed.CompletedCount = done;
                            managed.CopiedCount = updated;
                            managed.SkippedCount = skipped;
                            managed.FailedCount = failed;
                            managed.CurrentItem = Path.GetFileName(rel);
                        }
                        PublishEvent(managed);
                    }
                }

                lock (managed.SyncLock)
                {
                    managed.CompletedCount = done;
                    managed.CopiedCount = updated;
                    managed.SkippedCount = skipped;
                    managed.FailedCount = failed;
                    managed.State = ServerTaskState.Completed;
                    managed.FinishedAt = timeProvider.GetUtcNow();
                }
            }
            catch (OperationCanceledException)
            {
                MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
            }
            catch (Exception ex)
            {
                MarkTerminal(managed, ServerTaskState.Failed, "EXIF_SYNC_FAILED", ex.Message);
            }
            finally
            {
                ReleaseActiveSlot(managed);
                PublishEvent(managed);
            }
        });

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public TaskOperationResult StartDbRepair(string? libraryId)
    {
        if (!TryResolveTargetRoot(libraryId, out LibraryRoot? root, out TaskOperationResult? rootError))
        {
            return rootError!;
        }
        if (root!.IsInaccessible)
        {
            return Fail(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
        }
        if (!File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
        {
            return Fail(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
        }

        ManagedTask? managed = TryReserveTask(ServerTaskKind.DbRepair, root.Id);
        if (managed is null)
        {
            return Fail(StatusCodes.Status409Conflict, "TASK_ALREADY_RUNNING", "A database repair task is already running.");
        }

        PublishEvent(managed);
        _ = Task.Run(() =>
        {
            try
            {
                var progress = new SynchronousProgress<(int Scanned, int Removed)>(p =>
                {
                    managed.Cts.Token.ThrowIfCancellationRequested();
                    lock (managed.SyncLock)
                    {
                        managed.CompletedCount = p.Scanned;
                        managed.CopiedCount = p.Removed;
                    }
                    PublishEvent(managed);
                });

                using TransferJournal journal = TransferJournal.Open(root.RootPath);
                (int scanned, int removed) = journal.RepairDatabaseConsistency(root.RootPath, progress);
                managed.Cts.Token.ThrowIfCancellationRequested();
                journal.VacuumDatabase();

                lock (managed.SyncLock)
                {
                    managed.PlannedCount = scanned;
                    managed.CompletedCount = scanned;
                    managed.CopiedCount = removed;
                    managed.State = ServerTaskState.Completed;
                    managed.FinishedAt = timeProvider.GetUtcNow();
                }
            }
            catch (OperationCanceledException)
            {
                MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
            }
            catch (Exception ex)
            {
                MarkTerminal(managed, ServerTaskState.Failed, "DB_REPAIR_FAILED", ex.Message);
            }
            finally
            {
                ReleaseActiveSlot(managed);
                PublishEvent(managed);
            }
        });

        return new TaskOperationResult(true, StatusCodes.Status202Accepted, Task: managed.Snapshot());
    }

    public void Dispose()
    {
        foreach (ManagedTask task in tasks.Values)
        {
            task.PauseGate.Resume();
            task.Cts.Cancel();
            task.SleepGuard?.Dispose();
            task.SleepGuard = null;
            task.Cts.Dispose();
        }
    }

    private void ReleaseActiveSlot(ManagedTask managed)
    {
        activeByKind.TryRemove(new KeyValuePair<ServerTaskKind, string>(managed.Kind, managed.TaskId));
        managed.SleepGuard?.Dispose();
        managed.SleepGuard = null;
    }

    private ManagedTask? TryReserveTask(ServerTaskKind kind, string libraryId)
    {
        string taskId = Guid.NewGuid().ToString("N");
        bool preventSleep = settingsStore?.Snapshot().Preferences?.PreventSleepDuringTransfer ?? true;
        var managed = new ManagedTask
        {
            TaskId = taskId,
            Kind = kind,
            LibraryId = libraryId,
            StartedAt = timeProvider.GetUtcNow(),
            PauseGate = new TransferPauseGate(),
            Cts = new CancellationTokenSource(),
            SupportsPause = kind is ServerTaskKind.AndroidBackup or ServerTaskKind.IPhoneBackup or ServerTaskKind.IPhoneSync or ServerTaskKind.AndroidSync,
            SleepGuard = SystemSleepInhibitor.Acquire(preventSleep),
            State = ServerTaskState.Running
        };

        if (!activeByKind.TryAdd(kind, taskId))
        {
            managed.SleepGuard?.Dispose();
            managed.SleepGuard = null;
            managed.Cts.Dispose();
            return null;
        }

        tasks[taskId] = managed;
        return managed;
    }

    private static void RecordItem(ManagedTask managed, TaskTransferItem item)
    {
        lock (managed.SyncLock)
        {
            managed.Items.Add(item);
        }
    }

    private async Task RunAndroidBackupAsync(ManagedTask managed, AndroidBackupRequest request)
    {
        var sink = new ServerAndroidBackupSink(managed, this);
        try
        {
            AndroidBackupOutcome outcome = await androidOrchestrator
                .RunBackupAsync(request, managed.PauseGate, sink, managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = outcome.CopiedCount;
                managed.SkippedCount = outcome.SkippedCount;
                managed.FailedCount = outcome.FailedCount;
                managed.CompletedCount = outcome.CopiedCount + outcome.SkippedCount + outcome.FailedCount;
                managed.SpeedBytesPerSecond = 0;
                managed.FinishedAt = timeProvider.GetUtcNow();

                switch (outcome.Kind)
                {
                    case AndroidBackupOutcomeKind.Completed:
                    case AndroidBackupOutcomeKind.Empty:
                        managed.State = ServerTaskState.Completed;
                        break;
                    case AndroidBackupOutcomeKind.Cancelled:
                        managed.State = ServerTaskState.Cancelled;
                        break;
                    default:
                        managed.State = ServerTaskState.Failed;
                        managed.ErrorCode = "BACKUP_FAILED";
                        managed.ErrorMessage = outcome.ErrorMessage ?? outcome.Kind.ToString();
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
        }
        catch (Exception ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "BACKUP_FAILED", ex.Message);
        }
        finally
        {
            ReleaseActiveSlot(managed);
            PublishEvent(managed);
        }
    }

    private async Task RunGooglePhotosSyncAsync(ManagedTask managed, string archivePath, GooglePhotosSyncConfig config)
    {
        var progress = new SynchronousProgress<GooglePhotosProgressSnapshot>(snap =>
        {
            lock (managed.SyncLock)
            {
                if (managed.FinishedAt is not null)
                {
                    return;
                }

                managed.PlannedCount = snap.TotalFiles;
                managed.CopiedCount = snap.UploadedFiles;
                managed.SkippedCount = snap.SkippedFiles;
                managed.FailedCount = snap.FailedFiles;
                managed.CompletedCount = snap.UploadedFiles + snap.SkippedFiles + snap.FailedFiles;
                managed.TotalBytes = snap.TotalBytes;
                managed.BytesTransferred = snap.UploadedBytes;
                managed.SpeedBytesPerSecond = snap.SpeedBytesPerSecond;
                managed.CurrentItem = snap.CurrentFile;
            }

            PublishEvent(managed);
        });

        void OnGoogleItemProcessed(GooglePhotosProgressEvent evt)
        {
            string phase = evt.Phase?.Trim().ToLowerInvariant() ?? "";
            string? status = phase switch
            {
                "completed" or "uploaded" => "copied",
                "skipped" => "skipped",
                "error" or "failed" => "failed",
                _ => null
            };
            if (status is null)
            {
                return;
            }

            string rel = !string.IsNullOrWhiteSpace(evt.Path) ? evt.Path : evt.Filename;
            string name = !string.IsNullOrWhiteSpace(evt.Filename) ? evt.Filename : Path.GetFileName(rel);
            RecordItem(managed, new TaskTransferItem(
                Status: status,
                SourcePath: rel,
                TargetPath: rel,
                FileName: name,
                SizeBytes: evt.BytesTotal,
                SizeText: ByteSize.Humanize(evt.BytesTotal),
                Details: evt.Error));
        }

        try
        {
            GooglePhotosSyncResult result = await googlePhotosEngine
                .SyncAsync(archivePath, config, progress, onLog: null, onItemProcessed: OnGoogleItemProcessed, cancellationToken: managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = result.UploadedCount;
                managed.SkippedCount = result.SkippedCount;
                managed.FailedCount = result.FailedCount;
                managed.CompletedCount = result.UploadedCount + result.SkippedCount + result.FailedCount;
                managed.SpeedBytesPerSecond = 0;
                managed.FinishedAt = timeProvider.GetUtcNow();
                managed.State = managed.Cts.IsCancellationRequested ? ServerTaskState.Cancelled : ServerTaskState.Completed;
            }
        }
        catch (OperationCanceledException)
        {
            MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
        }
        catch (Exception ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "SYNC_FAILED", ex.Message);
        }
        finally
        {
            ReleaseActiveSlot(managed);
            PublishEvent(managed);
        }
    }

    private async Task RunIPhoneBackupAsync(ManagedTask managed, IPhoneBackupExecutionRequest request)
    {
        var progress = new SynchronousProgress<ProgressSnapshot>(snapshot =>
        {
            lock (managed.SyncLock)
            {
                if (managed.FinishedAt is not null)
                {
                    return;
                }

                managed.PlannedCount = snapshot.TotalFiles;
                managed.CopiedCount = snapshot.CopiedFiles;
                managed.SkippedCount = snapshot.SkippedFiles;
                managed.FailedCount = snapshot.FailedFiles;
                managed.CompletedCount = snapshot.CopiedFiles + snapshot.SkippedFiles + snapshot.FailedFiles;
                managed.TotalBytes = snapshot.TotalBytes;
                managed.BytesTransferred = snapshot.ProcessedBytes;
                managed.SpeedBytesPerSecond = snapshot.CurrentBytesPerSecond;
                managed.CurrentItem = snapshot.CurrentFileName;
            }

            PublishEvent(managed);
        });

        try
        {
            IPhoneBackupExecutionResult result = await iphoneBackupRunner
                .RunAsync(request, managed.PauseGate, progress, managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = result.CopiedCount;
                managed.SkippedCount = result.SkippedCount;
                managed.FailedCount = result.FailedCount;
                managed.CompletedCount = result.CopiedCount + result.SkippedCount + result.FailedCount;
                managed.SpeedBytesPerSecond = 0;
                managed.FinishedAt = timeProvider.GetUtcNow();
                managed.State = result.WasCancelled || managed.Cts.IsCancellationRequested
                    ? ServerTaskState.Cancelled
                    : ServerTaskState.Completed;
            }
        }
        catch (OperationCanceledException)
        {
            MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
        }
        catch (PreflightException ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "IPHONE_DRIVER_UNAVAILABLE", ex.Message);
        }
        catch (DeviceException ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "IPHONE_DEVICE_ERROR", ex.Message);
        }
        catch (Exception ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "BACKUP_FAILED", ex.Message);
        }
        finally
        {
            ReleaseActiveSlot(managed);
            PublishEvent(managed);
        }
    }

    private async Task RunIPhoneSyncAsync(ManagedTask managed, string archivePath, IPhoneExportConfig config)
    {
        var progress = CreateSnapshotProgress(managed);
        try
        {
            IPhoneSyncResult result = await iphoneSyncRunner
                .ExportAsync(archivePath, config, managed.PauseGate, progress, item => RecordItem(managed, item), managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.PlannedCount = result.TotalArchivedCount;
                managed.CopiedCount = result.CopiedCount;
                managed.SkippedCount = result.SkippedCount;
                managed.FailedCount = result.FailedCount;
                managed.CompletedCount = result.CopiedCount + result.SkippedCount + result.FailedCount;
                managed.BytesTransferred = result.TotalCopiedSizeBytes;
                managed.SpeedBytesPerSecond = 0;
                managed.FinishedAt = timeProvider.GetUtcNow();
                managed.State = managed.Cts.IsCancellationRequested ? ServerTaskState.Cancelled : ServerTaskState.Completed;
            }
        }
        catch (OperationCanceledException)
        {
            MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
        }
        catch (Exception ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "SYNC_FAILED", ex.Message);
        }
        finally
        {
            ReleaseActiveSlot(managed);
            PublishEvent(managed);
        }
    }

    private async Task RunAndroidSyncAsync(ManagedTask managed, string archivePath, AndroidSyncConfig config, bool confirmIdentityMismatch)
    {
        var progress = CreateSnapshotProgress(managed);
        try
        {
            AndroidSyncResult result = await androidSyncRunner
                .SyncAsync(archivePath, config, confirmIdentityMismatch, managed.PauseGate, progress, item => RecordItem(managed, item), managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = result.CopiedCount;
                managed.SkippedCount = result.SkippedCount;
                managed.FailedCount = result.FailedCount;
                managed.CompletedCount = result.CopiedCount + result.SkippedCount + result.FailedCount;
                managed.BytesTransferred = result.BytesCopied;
                managed.SpeedBytesPerSecond = 0;
                managed.FinishedAt = timeProvider.GetUtcNow();
                if (result.Aborted)
                {
                    managed.State = ServerTaskState.Failed;
                    managed.ErrorCode = "ANDROID_IDENTITY_UNCONFIRMED";
                    managed.ErrorMessage = "Target Android device identity could not be confirmed.";
                }
                else
                {
                    managed.State = managed.Cts.IsCancellationRequested ? ServerTaskState.Cancelled : ServerTaskState.Completed;
                }
            }
        }
        catch (OperationCanceledException)
        {
            MarkTerminal(managed, ServerTaskState.Cancelled, null, null);
        }
        catch (Exception ex)
        {
            MarkTerminal(managed, ServerTaskState.Failed, "SYNC_FAILED", ex.Message);
        }
        finally
        {
            ReleaseActiveSlot(managed);
            PublishEvent(managed);
        }
    }

    private SynchronousProgress<ProgressSnapshot> CreateSnapshotProgress(ManagedTask managed) =>
        new(snapshot =>
        {
            lock (managed.SyncLock)
            {
                if (managed.FinishedAt is not null)
                {
                    return;
                }

                managed.PlannedCount = snapshot.TotalFiles;
                managed.CopiedCount = snapshot.CopiedFiles;
                managed.SkippedCount = snapshot.SkippedFiles;
                managed.FailedCount = snapshot.FailedFiles;
                managed.CompletedCount = snapshot.CopiedFiles + snapshot.SkippedFiles + snapshot.FailedFiles;
                managed.TotalBytes = snapshot.TotalBytes;
                managed.BytesTransferred = snapshot.ProcessedBytes;
                managed.SpeedBytesPerSecond = snapshot.CurrentBytesPerSecond;
                managed.CurrentItem = snapshot.CurrentFileName;
            }

            PublishEvent(managed);
        });

    private static IPhoneRestoreScopeMode ParseRestoreScopeMode(string? rawMode, List<string>? targetRelativePaths)
    {
        if (!string.IsNullOrWhiteSpace(rawMode))
        {
            return rawMode.Trim().ToLowerInvariant() switch
            {
                "manual" or "manualselection" or "selected" => IPhoneRestoreScopeMode.ManualSelection,
                _ => IPhoneRestoreScopeMode.All
            };
        }

        return targetRelativePaths is { Count: > 0 }
            ? IPhoneRestoreScopeMode.ManualSelection
            : IPhoneRestoreScopeMode.All;
    }

    private void MarkTerminal(ManagedTask managed, ServerTaskState state, string? errorCode, string? errorMessage)
    {
        lock (managed.SyncLock)
        {
            managed.State = state;
            managed.SpeedBytesPerSecond = 0;
            managed.FinishedAt = timeProvider.GetUtcNow();
            managed.ErrorCode = errorCode;
            managed.ErrorMessage = errorMessage;
        }

        remoteService?.ObserveTaskTerminal(managed.Snapshot());
    }

    private void PublishEvent(ManagedTask managed)
    {
        ServerTaskStatus snap = managed.Snapshot();
        progressHub.Publish(new TaskProgressEvent(
            Type: "task.progress",
            Timestamp: timeProvider.GetUtcNow(),
            TaskId: snap.TaskId,
            Kind: snap.Kind,
            State: snap.State,
            PlannedCount: snap.PlannedCount,
            CompletedCount: snap.CompletedCount,
            CopiedCount: snap.CopiedCount,
            SkippedCount: snap.SkippedCount,
            FailedCount: snap.FailedCount,
            TotalBytes: snap.TotalBytes,
            BytesTransferred: snap.BytesTransferred,
            CurrentItem: snap.CurrentItem,
            ErrorCode: snap.ErrorCode,
            ErrorMessage: snap.ErrorMessage,
            SpeedBytesPerSecond: snap.SpeedBytesPerSecond,
            SupportsPause: snap.SupportsPause,
            Phase: snap.Phase));
    }

    private bool TryResolveTargetRoot(string? libraryId, out LibraryRoot? root, out TaskOperationResult? error)
    {
        libraryRegistry.Refresh();
        if (string.IsNullOrWhiteSpace(libraryId))
        {
            root = libraryRegistry.GetPrimaryRoot();
            if (root is null)
            {
                error = Fail(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "No primary archive root is configured.");
                return false;
            }

            error = null;
            return true;
        }

        if (!libraryRegistry.TryGet(libraryId, out root))
        {
            error = Fail(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            return false;
        }

        error = null;
        return true;
    }

    private bool HasInsufficientSpace(LibraryRoot root) =>
        root.TotalBytes > 0 && root.AvailableFreeBytes < minFreeBytesForBackup;

    private static TaskOperationResult Fail(int statusCode, string code, string message) =>
        new(false, statusCode, code, message);

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class ServerAndroidBackupSink(ManagedTask managed, ServerTaskManager owner) : IAndroidBackupSink
    {
        public void OnLog(string message) { }

        public void OnPlanned(int itemCount, int fileCount, long totalBytes)
        {
            lock (managed.SyncLock)
            {
                managed.PlannedCount = fileCount;
                managed.TotalBytes = totalBytes;
            }

            owner.PublishEvent(managed);
        }

        public void OnProgress(ProgressSnapshot snapshot)
        {
            lock (managed.SyncLock)
            {
                managed.PlannedCount = snapshot.TotalFiles;
                managed.CopiedCount = snapshot.CopiedFiles;
                managed.SkippedCount = snapshot.SkippedFiles;
                managed.FailedCount = snapshot.FailedFiles;
                managed.CompletedCount = snapshot.CopiedFiles + snapshot.SkippedFiles + snapshot.FailedFiles;
                managed.TotalBytes = snapshot.TotalBytes;
                managed.BytesTransferred = snapshot.ProcessedBytes;
                managed.SpeedBytesPerSecond = snapshot.CurrentBytesPerSecond;
                managed.CurrentItem = snapshot.CurrentFileName;
            }

            owner.PublishEvent(managed);
        }

        public void OnFileCompleted(AndroidTransferItemRecord record, int copiedCount, int skippedCount, int failedCount)
        {
            string status = record.Status switch
            {
                CopyStatus.Copied => "copied",
                CopyStatus.Skipped => "skipped",
                _ => "failed"
            };
            string fileName = Path.GetFileName(record.SourcePath);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = copiedCount;
                managed.SkippedCount = skippedCount;
                managed.FailedCount = failedCount;
                managed.CompletedCount = copiedCount + skippedCount + failedCount;
                managed.CurrentItem = fileName;
                managed.Items.Add(new TaskTransferItem(
                    Status: status,
                    SourcePath: record.SourcePath,
                    TargetPath: record.TargetPath,
                    FileName: fileName,
                    SizeBytes: record.SizeBytes,
                    SizeText: record.FileSizeText,
                    Details: record.Details));
            }

            owner.PublishEvent(managed);
        }
    }
}
