using System.Diagnostics;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Preflight;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Callback sink receiving live logs, planned counts, progress snapshots, and per-file completion records during an Android backup run.
/// </summary>
public interface IAndroidBackupSink
{
    /// <summary>Records a log message.</summary>
    void OnLog(string message);

    /// <summary>Reports the total planned displayed items, raw files, and bytes after remote enumeration.</summary>
    void OnPlanned(int itemCount, int fileCount, long totalBytes);

    /// <summary>Reports a throttled progress snapshot.</summary>
    void OnProgress(ProgressSnapshot snapshot);

    /// <summary>Reports completion of a single file transfer with running totals.</summary>
    void OnFileCompleted(AndroidTransferItemRecord record, int copiedCount, int skippedCount, int failedCount);
}

/// <summary>
/// UI-independent orchestrator for Android FTP connectivity tests, album discovery, and incremental media backup.
/// </summary>
public sealed class AndroidBackupOrchestrator
{
    private static readonly TimeSpan ConnectionTestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan AlbumScanTimeout = TimeSpan.FromSeconds(25);

    private readonly IAndroidFtpSessionFactory sessionFactory;
    private readonly IAndroidBackupConfigStore configStore;
    private readonly IArchiveProtectionGuard protectionGuard;
    private readonly IDeletedPhotoDecisionPolicy deletedPhotoDecisionPolicy;
    private readonly IUpdateWorkGate updateWorkGate;
    private readonly IStringLocalizer localizer;
    private readonly Func<IReadOnlyList<string>> findExistingLibraryRoots;
    private readonly TimeProvider timeProvider;

    /// <summary>Creates a new <see cref="AndroidBackupOrchestrator"/>.</summary>
    public AndroidBackupOrchestrator(
        IAndroidFtpSessionFactory sessionFactory,
        IAndroidBackupConfigStore configStore,
        IArchiveProtectionGuard protectionGuard,
        IDeletedPhotoDecisionPolicy deletedPhotoDecisionPolicy,
        IUpdateWorkGate updateWorkGate,
        IStringLocalizer localizer,
        Func<IReadOnlyList<string>>? findExistingLibraryRoots = null,
        TimeProvider? timeProvider = null)
    {
        this.sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        this.configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        this.protectionGuard = protectionGuard ?? throw new ArgumentNullException(nameof(protectionGuard));
        this.deletedPhotoDecisionPolicy = deletedPhotoDecisionPolicy ?? throw new ArgumentNullException(nameof(deletedPhotoDecisionPolicy));
        this.updateWorkGate = updateWorkGate ?? throw new ArgumentNullException(nameof(updateWorkGate));
        this.localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        this.findExistingLibraryRoots = findExistingLibraryRoots ?? LibraryStorageService.FindAllExistingLibraryRoots;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Tests connectivity and authentication against the configured Android FTP server.</summary>
    public async Task<AndroidConnectionTestResult> TestConnectionAsync(
        AndroidFtpEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        try
        {
            using IAndroidFtpSession client = sessionFactory.CreateSession();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ConnectionTestTimeout);

            await client.ConnectAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
            return new AndroidConnectionTestResult(Succeeded: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new AndroidConnectionTestResult(Succeeded: false, ErrorMessage: ex.Message);
        }
    }

    /// <summary>Scans the Android FTP server for eligible media albums using the configured filter options.</summary>
    public async Task<AndroidAlbumScanResult> ScanAlbumsAsync(
        AndroidFtpEndpoint endpoint,
        AndroidBackupFilterOptions filterOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(filterOptions);

        try
        {
            using IAndroidFtpSession client = sessionFactory.CreateSession();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(AlbumScanTimeout);

            await client.ConnectAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
            IReadOnlyList<AndroidAlbumItem> discovered = await client
                .DiscoverAlbumsAsync(filterOptions, timeoutCts.Token)
                .ConfigureAwait(false);

            return new AndroidAlbumScanResult(Succeeded: true, DiscoveredAlbums: discovered);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new AndroidAlbumScanResult(Succeeded: false, DiscoveredAlbums: [], ErrorMessage: ex.Message);
        }
    }

    /// <summary>Executes the full Android incremental backup pipeline without any UI-framework dependency.</summary>
    public async Task<AndroidBackupOutcome> RunBackupAsync(
        AndroidBackupRequest request,
        TransferPauseGate pauseGate,
        IAndroidBackupSink sink,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(pauseGate);
        ArgumentNullException.ThrowIfNull(sink);

        if (updateWorkGate.IsInstalling)
        {
            return new AndroidBackupOutcome(AndroidBackupOutcomeKind.BlockedByUpdateGate);
        }

        if (request.SelectedAlbumPaths.Count == 0)
        {
            return new AndroidBackupOutcome(AndroidBackupOutcomeKind.NoAlbumsSelected);
        }

        try
        {
            Directory.CreateDirectory(request.DestinationPath);
            if (!await protectionGuard.EnsureArchiveProtectionAsync(request.DestinationPath, cancellationToken).ConfigureAwait(false))
            {
                sink.OnLog(localizer.GetString("LibraryProtectionUnavailable", "无法确认图库保护状态，请先解锁或修复应用锁。"));
                return new AndroidBackupOutcome(AndroidBackupOutcomeKind.BlockedByProtection);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sink.OnLog(ex.Message);
            return new AndroidBackupOutcome(AndroidBackupOutcomeKind.BlockedByProtection, ErrorMessage: ex.Message);
        }

        sink.OnLog($"[INFO] 开始 Android 增量备份任务 -> 目标: {request.DestinationPath}");

        var preflight = new PreflightChecks();
        var organizer = new DateFolderOrganizer();
        int plannedItems = 0;
        int totalFiles = 0;
        int copied = 0;
        int skipped = 0;
        int failed = 0;
        long bytesCopied = 0;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            string effectiveDeviceId = string.IsNullOrWhiteSpace(request.DeviceId)
                ? request.Endpoint.Host
                : request.DeviceId;

            using IAndroidBackupClient client = sessionFactory.CreateBackupClient(
                request.Endpoint,
                effectiveDeviceId,
                request.DeviceModel);

            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);

            sink.OnLog("[INFO] 正在枚举选定相册中的媒体文件...");
            IReadOnlyList<RemoteFile> files = await client.EnumerateFilesAsync(
                request.SelectedAlbumPaths,
                request.FilterOptions,
                request.DateFrom,
                request.DateTo,
                cancellationToken).ConfigureAwait(false);

            totalFiles = files.Count;
            plannedItems = LivePhotoDetector.CountDisplayedItems(files.Select(f => f.Path));
            long totalBytes = files.Sum(f => f.Size);
            sink.OnPlanned(plannedItems, totalFiles, totalBytes);

            if (files.Count == 0)
            {
                sink.OnLog("[INFO] 未发现符合筛选条件的媒体文件。");
                return new AndroidBackupOutcome(AndroidBackupOutcomeKind.Empty);
            }

            sink.OnLog($"[INFO] 共发现 {plannedItems:N0} 张（文件 {files.Count:N0}），总计 {ByteSize.Humanize(totalBytes)}。");

            preflight.EnsureDestinationWritable(request.DestinationPath);
            preflight.EnsureSufficientFreeSpace(request.DestinationPath, totalBytes);

            OrganizeScheme scheme = AndroidBackupScopePlanner.ParseSchemeToken(request.SelectedSchemeToken);
            using var journal = TransferJournal.Open(request.DestinationPath);
            journal.BindDevice(client.Device?.Udid);
            DateTimeOffset runStartedAt = timeProvider.GetUtcNow();

            long backupSessionId = 0;
            if (client.Device is not null)
            {
                string deviceSerial = client.Device.Udid.StartsWith("android:", StringComparison.OrdinalIgnoreCase)
                    ? client.Device.Udid["android:".Length..]
                    : client.Device.Udid;
                string effectiveName = journal.RegisterOrUpdateDevice(
                    client.Device.Udid,
                    client.Device.Name,
                    client.Device.ProductType,
                    deviceSerial,
                    "Android",
                    runStartedAt);
                backupSessionId = journal.BeginBackupSession(
                    client.Device.Udid,
                    effectiveName,
                    client.Device.ProductType,
                    runStartedAt);
            }

            foreach (RemoteFile file in files)
            {
                journal.EnsurePending(file);
            }

            var progressModel = new TransferProgress(files.Count, totalBytes);
            var progressTarget = new DirectProgress<ProgressSnapshot>(sink.OnProgress);
            using var reporter = new ObservableProgressReporter(progressTarget, TimeSpan.FromMilliseconds(200));
            reporter.FileCompleted += (_, result) =>
            {
                sink.OnLog($"[{result.Status.ToString().ToUpperInvariant()}] {result.RelativeDestPath ?? result.File.Path}");
            };

            reporter.Start(progressModel);

            var fallbackRoots = findExistingLibraryRoots()
                .Where(root => !string.Equals(root, request.DestinationPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var fallbackJournals = new List<TransferJournal>();
            foreach (string fRoot in fallbackRoots)
            {
                try
                {
                    fallbackJournals.Add(TransferJournal.OpenReadOnly(fRoot));
                }
                catch
                {
                    // Ignore unreadable fallback roots.
                }
            }

            try
            {
                BackupVerificationSettings verification = configStore.LoadVerificationSettings();
                using var copier = new FileCopier(
                    client,
                    journal,
                    organizer,
                    new ExifMetadataExtractor(),
                    request.DestinationPath,
                    scheme,
                    readTimeout: TimeSpan.FromSeconds(30),
                    onBytesStreamed: progressModel.RecordBytes,
                    verifyHash: false,
                    deviceSubfolder: request.DeviceSubdir,
                    fallbackJournals: fallbackJournals,
                    strictVerification: verification.StrictBackupVerification,
                    fastVerification: verification.FastBackupVerification,
                    rebackupDeleted: verification.RebackupDeletedPhotos,
                    deletedPhotoDecision: deletedPhotoDecisionPolicy.DecideDeletedPhoto);

                copier.CleanStaging();
                stopwatch.Restart();

                foreach (RemoteFile file in files)
                {
                    await pauseGate.WaitAsync(cancellationToken, client.KeepAliveAsync).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    progressModel.StartFile(DateFolderOrganizer.ExtractFileName(file.Path), file.Size);

                    CopyResult result = await copier.CopyAsync(file, cancellationToken).ConfigureAwait(false);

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
                            ?? organizer.GetRelativeDestination(file, null, scheme, request.DeviceSubdir);
                    }

                    string fullDestPath = !string.IsNullOrWhiteSpace(relPath)
                        ? Path.Combine(request.DestinationPath, relPath)
                        : string.Empty;

                    string details = result.Error ?? (result.Status == CopyStatus.Skipped
                        ? localizer.GetString("MsgStatusSkipped", "已存在 / 增量跳过")
                        : localizer.GetString("MsgStatusSuccess", "成功"));

                    var record = new AndroidTransferItemRecord(
                        result.Status,
                        file.Path,
                        relPath ?? string.Empty,
                        fullDestPath,
                        file.Size,
                        ByteSize.Humanize(file.Size),
                        result.Status.ToString(),
                        details);

                    switch (result.Status)
                    {
                        case CopyStatus.Copied:
                            copied++;
                            bytesCopied += result.BytesCopied;
                            if (backupSessionId > 0 && !string.IsNullOrWhiteSpace(record.TargetPath))
                            {
                                journal.RecordHistoryItem(
                                    backupSessionId,
                                    file.Path,
                                    record.TargetPath,
                                    file.Size,
                                    timeProvider.GetUtcNow(),
                                    Path.GetExtension(file.Path).TrimStart('.'));
                            }

                            break;

                        case CopyStatus.Skipped:
                            skipped++;
                            break;

                        case CopyStatus.Failed:
                            failed++;
                            break;
                    }

                    sink.OnFileCompleted(record, copied, skipped, failed);
                }

                await pauseGate.WaitAsync(cancellationToken, client.KeepAliveAsync).ConfigureAwait(false);
                stopwatch.Stop();

                if (backupSessionId > 0)
                {
                    journal.CompleteBackupSession(backupSessionId, copied, bytesCopied, failed > 0 ? "Partial" : "Completed");
                }

                journal.RecordRun(
                    runStartedAt,
                    timeProvider.GetUtcNow(),
                    "copy",
                    copied,
                    skipped,
                    failed,
                    exitCode: 0,
                    client.Device?.Udid);

                sink.OnLog($"[SUMMARY] 备份完成！传输: {copied} 项 ({ByteSize.Humanize(bytesCopied)})，跳过: {skipped} 项，耗时: {stopwatch.Elapsed:mm\\:ss}");

                return new AndroidBackupOutcome(
                    AndroidBackupOutcomeKind.Completed,
                    plannedItems,
                    totalFiles,
                    copied,
                    skipped,
                    failed,
                    bytesCopied,
                    stopwatch.Elapsed);
            }
            finally
            {
                if (File.Exists(TransferJournal.ResolveDatabasePath(request.DestinationPath)))
                {
                    try
                    {
                        var catalog = new LibraryCatalog(request.DestinationPath);
                        catalog.ReadMedia();
                        catalog.Save();
                    }
                    catch (Exception ex)
                    {
                        sink.OnLog("[LIBRARY] " + ex.Message);
                    }
                }

                foreach (TransferJournal fj in fallbackJournals)
                {
                    fj.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            sink.OnLog("[WARN] 备份过程被用户取消。");
            return new AndroidBackupOutcome(
                AndroidBackupOutcomeKind.Cancelled,
                plannedItems,
                totalFiles,
                copied,
                skipped,
                failed,
                bytesCopied,
                stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            sink.OnLog($"[ERROR] 备份异常: {ex.Message}");
            return new AndroidBackupOutcome(
                AndroidBackupOutcomeKind.Failed,
                plannedItems,
                totalFiles,
                copied,
                skipped,
                failed,
                bytesCopied,
                stopwatch.Elapsed,
                ErrorMessage: ex.Message);
        }
        finally
        {
            pauseGate.Resume();
        }
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
