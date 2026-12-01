using System.Collections.Concurrent;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Android;
using PicHarbor.Core.Errors;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Transfer;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Tasks;

public sealed record TaskOperationResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    ServerTaskStatus? Task = null);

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
        public string? CurrentItem { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }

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
                    ErrorMessage);
            }
        }
    }

    public const long DefaultMinFreeBytesForBackup = 512L * 1024 * 1024;

    private readonly LibraryRootRegistry libraryRegistry;
    private readonly AndroidBackupOrchestrator androidOrchestrator;
    private readonly IGooglePhotosEngine googlePhotosEngine;
    private readonly IIPhoneBackupRunner iphoneBackupRunner;
    private readonly TaskProgressHub progressHub;
    private readonly GooglePhotosCredentialStore? googlePhotosCredentialStore;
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
        TimeProvider? timeProvider = null,
        long minFreeBytesForBackup = DefaultMinFreeBytesForBackup)
    {
        this.libraryRegistry = libraryRegistry;
        this.androidOrchestrator = androidOrchestrator;
        this.googlePhotosEngine = googlePhotosEngine;
        this.iphoneBackupRunner = iphoneBackupRunner;
        this.progressHub = progressHub;
        this.googlePhotosCredentialStore = googlePhotosCredentialStore;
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

        var backupRequest = new AndroidBackupRequest(
            Endpoint: new AndroidFtpEndpoint(request.Host.Trim(), request.Port, request.Username ?? "", request.Password ?? ""),
            DeviceId: request.DeviceId ?? "",
            DeviceModel: string.IsNullOrWhiteSpace(request.DeviceModel) ? "Android" : request.DeviceModel.Trim(),
            DestinationPath: root.RootPath,
            DeviceSubdir: validatedSubdir ?? "",
            SelectedSchemeToken: string.IsNullOrWhiteSpace(request.OrganizeScheme) ? "month" : request.OrganizeScheme.Trim(),
            SelectedAlbumPaths: request.SelectedAlbumPaths,
            FilterOptions: new AndroidBackupFilterOptions
            {
                IncludePhotos = request.IncludePhotos,
                IncludeVideos = request.IncludeVideos
            },
            DateFrom: null,
            DateTo: null);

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

        var executionRequest = new IPhoneBackupExecutionRequest(
            DestinationPath: root.RootPath,
            DeviceSubdir: validatedSubdir,
            OrganizeScheme: request.OrganizeScheme);

        PublishEvent(managed);
        _ = Task.Run(() => RunIPhoneBackupAsync(managed, executionRequest));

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
            if (managed.State != ServerTaskState.Running)
            {
                return Fail(StatusCodes.Status409Conflict, "TASK_NOT_RUNNING", "Only a running task can be paused.");
            }

            managed.PauseGate.Pause();
            managed.State = ServerTaskState.Paused;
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

    public void Dispose()
    {
        foreach (ManagedTask task in tasks.Values)
        {
            task.PauseGate.Resume();
            task.Cts.Cancel();
            task.Cts.Dispose();
        }
    }

    private ManagedTask? TryReserveTask(ServerTaskKind kind, string libraryId)
    {
        string taskId = Guid.NewGuid().ToString("N");
        var managed = new ManagedTask
        {
            TaskId = taskId,
            Kind = kind,
            LibraryId = libraryId,
            StartedAt = timeProvider.GetUtcNow(),
            PauseGate = new TransferPauseGate(),
            Cts = new CancellationTokenSource(),
            State = ServerTaskState.Running
        };

        if (!activeByKind.TryAdd(kind, taskId))
        {
            managed.Cts.Dispose();
            return null;
        }

        tasks[taskId] = managed;
        return managed;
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
            activeByKind.TryRemove(new KeyValuePair<ServerTaskKind, string>(managed.Kind, managed.TaskId));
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
                managed.CurrentItem = snap.CurrentFile;
            }

            PublishEvent(managed);
        });

        try
        {
            GooglePhotosSyncResult result = await googlePhotosEngine
                .SyncAsync(archivePath, config, progress, onLog: null, onItemProcessed: null, cancellationToken: managed.Cts.Token)
                .ConfigureAwait(false);

            lock (managed.SyncLock)
            {
                managed.CopiedCount = result.UploadedCount;
                managed.SkippedCount = result.SkippedCount;
                managed.FailedCount = result.FailedCount;
                managed.CompletedCount = result.UploadedCount + result.SkippedCount + result.FailedCount;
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
            activeByKind.TryRemove(new KeyValuePair<ServerTaskKind, string>(managed.Kind, managed.TaskId));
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
            activeByKind.TryRemove(new KeyValuePair<ServerTaskKind, string>(managed.Kind, managed.TaskId));
            PublishEvent(managed);
        }
    }

    private void MarkTerminal(ManagedTask managed, ServerTaskState state, string? errorCode, string? errorMessage)
    {
        lock (managed.SyncLock)
        {
            managed.State = state;
            managed.FinishedAt = timeProvider.GetUtcNow();
            managed.ErrorCode = errorCode;
            managed.ErrorMessage = errorMessage;
        }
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
            ErrorMessage: snap.ErrorMessage));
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
                managed.CurrentItem = snapshot.CurrentFileName;
            }

            owner.PublishEvent(managed);
        }

        public void OnFileCompleted(AndroidTransferItemRecord record, int copiedCount, int skippedCount, int failedCount)
        {
            lock (managed.SyncLock)
            {
                managed.CopiedCount = copiedCount;
                managed.SkippedCount = skippedCount;
                managed.FailedCount = failedCount;
                managed.CompletedCount = copiedCount + skippedCount + failedCount;
                managed.CurrentItem = Path.GetFileName(record.SourcePath);
            }

            owner.PublishEvent(managed);
        }
    }
}
