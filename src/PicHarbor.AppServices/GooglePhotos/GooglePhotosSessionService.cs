using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.GooglePhotos;

namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// Callback sink receiving live logs, preparation progress, transfer progress, and per-item outcomes from <see cref="GooglePhotosSessionService"/>.
/// </summary>
public interface IGooglePhotosSyncSink
{
    /// <summary>Records a log entry.</summary>
    void OnLog(string message);

    /// <summary>Reports upload-plan preparation progress.</summary>
    void OnPreparationProgress(GooglePhotosPreparationProgress progress);

    /// <summary>Reports aggregated upload or finalization progress.</summary>
    void OnProgress(GooglePhotosProgressView progress);

    /// <summary>Reports completion of a single item (and whether a previous failure entry was cleared).</summary>
    void OnItemProcessed(GooglePhotosSyncItemRecord record, bool removedFromFailed, bool updatedExistingFailed, bool isRetry);
}

/// <summary>
/// UI-independent session service for Google Photos proxy/auth verification, upload-plan lifecycle (start/pause/resume/retry/terminate),
/// and progress/item aggregation.
/// </summary>
public sealed class GooglePhotosSessionService : IDisposable
{
    private readonly IGooglePhotosEngine engine;
    private readonly IUpdateWorkGate updateWorkGate;
    private readonly IStringLocalizer localizer;
    private readonly Func<string, bool> fileExists;

    private readonly object recordsLock = new();
    private readonly List<GooglePhotosSyncItemRecord> uploadedRecords = [];
    private readonly List<GooglePhotosSyncItemRecord> skippedRecords = [];
    private readonly List<GooglePhotosSyncItemRecord> failedRecords = [];

    private CancellationTokenSource? runCts;
    private List<string> activePlanCandidateFiles = [];
    private GooglePhotosUploadPlan? activeUploadPlan;

    /// <summary>Creates a new <see cref="GooglePhotosSessionService"/>.</summary>
    public GooglePhotosSessionService(
        IGooglePhotosEngine engine,
        IUpdateWorkGate updateWorkGate,
        IStringLocalizer localizer,
        Func<string, bool>? fileExists = null)
    {
        this.engine = engine;
        this.updateWorkGate = updateWorkGate;
        this.localizer = localizer;
        this.fileExists = fileExists ?? File.Exists;
    }

    /// <summary>Gets whether a sync, resume, or retry operation is currently active.</summary>
    public bool IsSyncing { get; private set; }

    /// <summary>Gets whether the active upload plan is paused with retained progress.</summary>
    public bool IsPaused { get; private set; }

    /// <summary>Gets whether a pause was requested for the active run.</summary>
    public bool IsPauseRequested { get; private set; }

    /// <summary>Gets whether a hard stop/cancel was requested for the active run.</summary>
    public bool IsStopRequested { get; private set; }

    /// <summary>Gets whether upload preparation is currently running.</summary>
    public bool PreparationInProgress { get; private set; }

    /// <summary>Gets total planned files in the active session.</summary>
    public int ActivePlanTotalFiles { get; private set; }

    /// <summary>Gets total planned bytes in the active session.</summary>
    public long ActivePlanTotalBytes { get; private set; }

    /// <summary>Gets cumulative uploaded bytes in the active session.</summary>
    public long ActivePlanUploadedBytes { get; private set; }

    /// <summary>Gets the running uploaded file count.</summary>
    public int UploadedCount { get; private set; }

    /// <summary>Gets the running skipped file count.</summary>
    public int SkippedCount { get; private set; }

    /// <summary>Gets the running failed file count.</summary>
    public int FailedCount { get; private set; }

    /// <summary>Gets a snapshot of currently tracked uploaded items.</summary>
    public IReadOnlyList<GooglePhotosSyncItemRecord> GetUploadedRecords()
    {
        lock (recordsLock) { return uploadedRecords.ToList(); }
    }

    /// <summary>Gets a snapshot of currently tracked skipped items.</summary>
    public IReadOnlyList<GooglePhotosSyncItemRecord> GetSkippedRecords()
    {
        lock (recordsLock) { return skippedRecords.ToList(); }
    }

    /// <summary>Gets a snapshot of currently tracked failed items.</summary>
    public IReadOnlyList<GooglePhotosSyncItemRecord> GetFailedRecords()
    {
        lock (recordsLock) { return failedRecords.ToList(); }
    }

    /// <summary>Tests proxy connectivity and returns whether a bare port string should be normalized.</summary>
    public async Task<GooglePhotosProxyTestOutcome> TestProxyAsync(string proxy, CancellationToken cancellationToken = default)
    {
        GooglePhotosProxyTestResult result = await engine.TestProxyAsync(proxy, cancellationToken).ConfigureAwait(false);
        string? normalizedToAdopt = null;
        if (result.Success &&
            !string.IsNullOrWhiteSpace(result.NormalizedProxy) &&
            !string.IsNullOrWhiteSpace(proxy) &&
            proxy != result.NormalizedProxy &&
            int.TryParse(proxy.Trim(), out _))
        {
            normalizedToAdopt = result.NormalizedProxy;
        }

        return new GooglePhotosProxyTestOutcome(result.Success, result.Message, normalizedToAdopt);
    }

    /// <summary>Verifies Google Photos credentials against the engine.</summary>
    public async Task<GooglePhotosAuthTestOutcome> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default)
    {
        GooglePhotosAuthTestResult result = await engine.TestAuthAsync(config, cancellationToken).ConfigureAwait(false);
        return new GooglePhotosAuthTestOutcome(result.Success, result.Email, result.ExchangedAuthData, result.ErrorMessage);
    }

    /// <summary>Requests a graceful pause of the active run, preserving remaining plan state.</summary>
    public bool RequestPause()
    {
        if (runCts is null || runCts.IsCancellationRequested)
        {
            return false;
        }

        IsPauseRequested = true;
        runCts.Cancel();
        return true;
    }

    /// <summary>Requests a full stop/cancel of the active run and clears paused state.</summary>
    public void RequestCancel()
    {
        IsStopRequested = true;
        IsPauseRequested = false;
        IsPaused = false;
        runCts?.Cancel();
    }

    /// <summary>Clears the active upload plan, progress totals, and item detail lists.</summary>
    public void TerminatePlan()
    {
        IsPaused = false;
        activePlanCandidateFiles.Clear();
        activeUploadPlan = null;
        ActivePlanTotalFiles = 0;
        ActivePlanTotalBytes = 0;
        ActivePlanUploadedBytes = 0;
        UploadedCount = 0;
        SkippedCount = 0;
        FailedCount = 0;
        lock (recordsLock)
        {
            uploadedRecords.Clear();
            skippedRecords.Clear();
            failedRecords.Clear();
        }
    }

    /// <summary>Starts a fresh Google Photos sync session: prepares the upload plan and executes sync.</summary>
    public async Task<GooglePhotosSessionOutcome> StartSyncAsync(
        string archivePath,
        GooglePhotosSyncConfig config,
        IGooglePhotosSyncSink sink,
        CancellationToken cancellationToken = default)
    {
        if (updateWorkGate.IsInstalling)
        {
            return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.BlockedByUpdateGate);
        }

        TerminatePlan();
        IsStopRequested = false;
        PreparationInProgress = true;
        IsSyncing = true;
        IsPauseRequested = false;

        runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = runCts.Token;

        bool preparationActive = true;
        bool planResolved = false;

        var prepProgress = new DirectProgress<GooglePhotosPreparationProgress>(p =>
        {
            if (preparationActive && !IsPauseRequested)
            {
                sink.OnPreparationProgress(p);
            }
        });

        var uploadProgress = new DirectProgress<GooglePhotosProgressSnapshot>(s =>
        {
            preparationActive = false;
            PreparationInProgress = false;
            UploadedCount = s.UploadedFiles;
            SkippedCount = s.SkippedFiles;
            FailedCount = s.FailedFiles;
            ActivePlanUploadedBytes = s.UploadedBytes;
            sink.OnProgress(BuildProgressView(s, isRetry: false, IsPauseRequested, localizer));
        });

        try
        {
            try
            {
                activeUploadPlan = await Task.Run(
                    () => engine.PrepareUpload(archivePath, config, ct, prepProgress),
                    ct).ConfigureAwait(false);
                activePlanCandidateFiles = activeUploadPlan.Files.Select(f => f.Path).ToList();
                ActivePlanTotalFiles = activePlanCandidateFiles.Count;
                ActivePlanTotalBytes = activeUploadPlan.TotalBytes;
                ActivePlanUploadedBytes = 0;
                planResolved = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new GooglePhotosSessionOutcome(
                    GooglePhotosSessionOutcomeKind.PrepareFailed,
                    ErrorMessage: ex.Message);
            }

            if (activePlanCandidateFiles.Count == 0 && config.ScopeMode != GooglePhotosScopeMode.CustomTarget)
            {
                return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.NoCandidates);
            }

            ct.ThrowIfCancellationRequested();
            preparationActive = false;
            PreparationInProgress = false;

            string effectiveAlbumName = GooglePhotosScopeService.ResolveEffectiveAlbumName(config, localizer);
            GooglePhotosSyncResult result = await engine.SyncAsync(
                archivePath,
                config,
                uploadProgress,
                sink.OnLog,
                evt => ProcessAndNotifyItem(evt, archivePath, effectiveAlbumName, isRetry: false, sink),
                ct,
                preparedPlan: activeUploadPlan).ConfigureAwait(false);

            UploadedCount = result.UploadedCount;
            SkippedCount = result.SkippedCount;
            FailedCount = result.FailedCount;
            IsPaused = false;

            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Completed,
                result.UploadedCount,
                result.SkippedCount,
                result.FailedCount,
                ActivePlanTotalFiles);
        }
        catch (OperationCanceledException)
        {
            if (IsPauseRequested && planResolved)
            {
                IsPaused = true;
                sink.OnLog($"[INFO] 上传已成功暂停。进度已保留 ({UploadedCount} 已上传, {SkippedCount} 已跳过, {FailedCount} 失败)。");
                sink.OnLog("[INFO] 您可以随时点击【继续上传】恢复剩余进度，或点击【重试失败文件】重新上传失败项。");
                return new GooglePhotosSessionOutcome(
                    GooglePhotosSessionOutcomeKind.Paused,
                    UploadedCount,
                    SkippedCount,
                    FailedCount,
                    ActivePlanTotalFiles);
            }

            sink.OnLog("[INFO] 上传已停止。");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Stopped,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles);
        }
        catch (Exception ex)
        {
            sink.OnLog($"[ERROR] 同步失败: {ex.Message}");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Failed,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles,
                ex.Message);
        }
        finally
        {
            preparationActive = false;
            PreparationInProgress = false;
            IsSyncing = false;
            IsPauseRequested = false;
            runCts?.Dispose();
            runCts = null;
        }
    }

    /// <summary>Computes the remaining uncompleted files for a paused plan.</summary>
    public List<string> GetRemainingFilesForResume()
    {
        HashSet<string> completedSet;
        lock (recordsLock)
        {
            completedSet = uploadedRecords
                .Select(u => u.FullPath)
                .Concat(skippedRecords.Select(s => s.FullPath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        return activePlanCandidateFiles
            .Where(f => !completedSet.Contains(f) && fileExists(f))
            .ToList();
    }

    /// <summary>Resumes a previously paused upload plan from its remaining uncompleted files.</summary>
    public async Task<GooglePhotosSessionOutcome> ResumeSyncAsync(
        string archivePath,
        GooglePhotosSyncConfig baseConfig,
        IGooglePhotosSyncSink sink,
        CancellationToken cancellationToken = default)
    {
        if (updateWorkGate.IsInstalling)
        {
            return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.BlockedByUpdateGate);
        }

        List<string> remainingFiles = GetRemainingFilesForResume();
        if (remainingFiles.Count == 0)
        {
            IsPaused = false;
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.AllAlreadyDone,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles);
        }

        IsStopRequested = false;
        IsSyncing = true;
        IsPaused = false;
        IsPauseRequested = false;

        runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = runCts.Token;

        baseConfig.ExplicitTargetFiles = remainingFiles;
        baseConfig.BaseUploadedFiles = UploadedCount;
        baseConfig.BaseSkippedFiles = SkippedCount;
        baseConfig.BaseFailedFiles = FailedCount;
        baseConfig.BaseUploadedBytes = ActivePlanUploadedBytes;
        baseConfig.SessionTotalFiles = ActivePlanTotalFiles;
        baseConfig.SessionTotalBytes = ActivePlanTotalBytes;

        var uploadProgress = new DirectProgress<GooglePhotosProgressSnapshot>(s =>
        {
            UploadedCount = s.UploadedFiles;
            SkippedCount = s.SkippedFiles;
            FailedCount = s.FailedFiles;
            ActivePlanUploadedBytes = s.UploadedBytes;
            sink.OnProgress(BuildProgressView(s, isRetry: false, IsPauseRequested, localizer));
        });

        try
        {
            string effectiveAlbumName = GooglePhotosScopeService.ResolveEffectiveAlbumName(baseConfig, localizer);
            GooglePhotosSyncResult result = await engine.SyncAsync(
                archivePath,
                baseConfig,
                uploadProgress,
                sink.OnLog,
                evt => ProcessAndNotifyItem(evt, archivePath, effectiveAlbumName, isRetry: false, sink),
                ct,
                preparedPlan: activeUploadPlan?.SelectFiles(remainingFiles)).ConfigureAwait(false);

            UploadedCount = result.UploadedCount;
            SkippedCount = result.SkippedCount;
            FailedCount = result.FailedCount;
            IsPaused = false;

            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Completed,
                result.UploadedCount,
                result.SkippedCount,
                result.FailedCount,
                ActivePlanTotalFiles);
        }
        catch (OperationCanceledException)
        {
            if (IsPauseRequested)
            {
                IsPaused = true;
                sink.OnLog($"[INFO] 上传已成功暂停。进度已保留 ({UploadedCount} 已上传, {SkippedCount} 已跳过, {FailedCount} 失败)。");
                sink.OnLog("[INFO] 您可以随时点击【继续上传】恢复剩余进度，或点击【重试失败文件】重新上传失败项。");
                return new GooglePhotosSessionOutcome(
                    GooglePhotosSessionOutcomeKind.Paused,
                    UploadedCount,
                    SkippedCount,
                    FailedCount,
                    ActivePlanTotalFiles);
            }

            sink.OnLog("[INFO] 上传已停止。");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Stopped,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles);
        }
        catch (Exception ex)
        {
            sink.OnLog($"[ERROR] 继续上传失败: {ex.Message}");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Failed,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles,
                ex.Message);
        }
        finally
        {
            IsSyncing = false;
            IsPauseRequested = false;
            runCts?.Dispose();
            runCts = null;
        }
    }

    /// <summary>Gets distinct existing local file paths for currently tracked failed items.</summary>
    public List<string> GetRetryableFailedFiles(out bool hasAnyFailedRecords)
    {
        lock (recordsLock)
        {
            hasAnyFailedRecords = failedRecords.Count > 0;
            return failedRecords
                .Select(f => f.FullPath)
                .Where(f => !string.IsNullOrWhiteSpace(f) && fileExists(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Retries all previously failed items that still exist on disk.</summary>
    public async Task<GooglePhotosSessionOutcome> RetryFailedAsync(
        string archivePath,
        GooglePhotosSyncConfig baseConfig,
        IGooglePhotosSyncSink sink,
        CancellationToken cancellationToken = default)
    {
        if (updateWorkGate.IsInstalling)
        {
            return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.BlockedByUpdateGate);
        }

        List<string> retryTargetFiles = GetRetryableFailedFiles(out bool hasAnyFailed);
        if (!hasAnyFailed)
        {
            return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.NoFailedToRetry);
        }

        if (retryTargetFiles.Count == 0)
        {
            return new GooglePhotosSessionOutcome(GooglePhotosSessionOutcomeKind.RetryTargetsMissing);
        }

        bool wasPaused = IsPaused;
        IsPaused = false;
        IsStopRequested = false;
        IsSyncing = true;
        IsPauseRequested = false;

        runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = runCts.Token;

        baseConfig.SkipExistingFilenames = false;
        baseConfig.ExplicitTargetFiles = retryTargetFiles;

        var uploadProgress = new DirectProgress<GooglePhotosProgressSnapshot>(s =>
        {
            sink.OnProgress(BuildProgressView(s, isRetry: true, IsPauseRequested, localizer));
        });

        try
        {
            string effectiveAlbumName = GooglePhotosScopeService.ResolveEffectiveAlbumName(baseConfig, localizer);
            GooglePhotosSyncResult result = await engine.SyncAsync(
                archivePath,
                baseConfig,
                uploadProgress,
                sink.OnLog,
                evt => ProcessAndNotifyItem(evt, archivePath, effectiveAlbumName, isRetry: true, sink),
                ct,
                preparedPlan: activeUploadPlan?.SelectFiles(retryTargetFiles)).ConfigureAwait(false);

            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Completed,
                result.UploadedCount,
                result.SkippedCount,
                result.FailedCount,
                ActivePlanTotalFiles);
        }
        catch (OperationCanceledException)
        {
            sink.OnLog("[INFO] 重试操作已停止。");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Stopped,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles);
        }
        catch (Exception ex)
        {
            sink.OnLog($"[ERROR] 重试异常: {ex.Message}");
            return new GooglePhotosSessionOutcome(
                GooglePhotosSessionOutcomeKind.Failed,
                UploadedCount,
                SkippedCount,
                FailedCount,
                ActivePlanTotalFiles,
                ex.Message);
        }
        finally
        {
            IsSyncing = false;
            runCts?.Dispose();
            runCts = null;
            if ((wasPaused || IsPauseRequested) && !IsStopRequested)
            {
                IsPaused = true;
            }
        }
    }

    /// <summary>Aggregates a raw engine progress snapshot into UI-ready progress/finalization values.</summary>
    public static GooglePhotosProgressView BuildProgressView(
        GooglePhotosProgressSnapshot snapshot,
        bool isRetry,
        bool isPauseRequested,
        IStringLocalizer localizer)
    {
        int processed = snapshot.UploadedFiles + snapshot.SkippedFiles + snapshot.FailedFiles;
        int remaining = Math.Max(0, snapshot.TotalFiles - processed);
        string transferredSizeText = $"{GooglePhotosScopeService.FormatSize(snapshot.UploadedBytes)} / {GooglePhotosScopeService.FormatSize(snapshot.TotalBytes)}";

        if (snapshot.Stage is ("archiving" or "preparing_records" or "saving_records" or "finishing") and string stage)
        {
            if (isPauseRequested)
            {
                return new GooglePhotosProgressView(
                    snapshot.OverallPercent, false, true, true,
                    snapshot.UploadedFiles, snapshot.SkippedFiles, snapshot.FailedFiles, remaining,
                    snapshot.UploadedBytes, snapshot.TotalBytes, transferredSizeText,
                    snapshot.SpeedBytesPerSecond,
                    snapshot.SpeedBytesPerSecond > 0 ? $"{GooglePhotosScopeService.FormatSize((long)snapshot.SpeedBytesPerSecond)}/s" : "--",
                    null, snapshot.CurrentFile, stage, string.Empty, snapshot.CurrentFilePercent,
                    string.Empty, string.Empty, []);
            }

            string phaseLabel = ResolveFinalizationPhaseLabel(stage, localizer);
            bool indeterminate = snapshot.StageTotal <= 0;
            double percent = snapshot.StageTotal > 0
                ? Math.Clamp(100d * snapshot.StageProcessed / snapshot.StageTotal, 0, 100)
                : 0;

            return new GooglePhotosProgressView(
                percent, indeterminate, true, false,
                snapshot.UploadedFiles, snapshot.SkippedFiles, snapshot.FailedFiles, remaining,
                snapshot.UploadedBytes, snapshot.TotalBytes, transferredSizeText,
                0, "--", null, "--", stage, phaseLabel, snapshot.CurrentFilePercent,
                snapshot.StageTotal > 0 ? "FmtGoogleFinalizationProgress" : "FmtGoogleFinalizationPending",
                snapshot.StageTotal > 0 ? "{0}：{1:N0} / {2:N0}" : "{0}，请稍候…",
                snapshot.StageTotal > 0 ? [phaseLabel, snapshot.StageProcessed, snapshot.StageTotal] : [phaseLabel]);
        }

        string speedText = snapshot.SpeedBytesPerSecond > 0
            ? $"{GooglePhotosScopeService.FormatSize((long)snapshot.SpeedBytesPerSecond)}/s"
            : "--";

        TimeSpan? eta = null;
        if (snapshot.SpeedBytesPerSecond > 1024 && snapshot.TotalBytes > snapshot.UploadedBytes)
        {
            double seconds = (snapshot.TotalBytes - snapshot.UploadedBytes) / snapshot.SpeedBytesPerSecond;
            eta = TimeSpan.FromSeconds(seconds);
        }

        return new GooglePhotosProgressView(
            snapshot.OverallPercent,
            false,
            false,
            false,
            snapshot.UploadedFiles,
            snapshot.SkippedFiles,
            snapshot.FailedFiles,
            remaining,
            snapshot.UploadedBytes,
            snapshot.TotalBytes,
            transferredSizeText,
            snapshot.SpeedBytesPerSecond,
            speedText,
            eta,
            snapshot.CurrentFile,
            "engine",
            snapshot.CurrentPhase,
            snapshot.CurrentFilePercent,
            isRetry ? "FmtGoogleRetryProgress" : "FmtGoogleProgress",
            isRetry ? "重试进度: {0:F1}% ({1}/{2})" : "进度: {0:F1}% ({1}/{2})",
            [snapshot.OverallPercent, processed, snapshot.TotalFiles]);
    }

    /// <summary>Disposes any active cancellation token source.</summary>
    public void Dispose() => runCts?.Dispose();

    private void ProcessAndNotifyItem(
        GooglePhotosProgressEvent evt,
        string archivePath,
        string? albumName,
        bool isRetry,
        IGooglePhotosSyncSink sink)
    {
        string fullPath = !string.IsNullOrWhiteSpace(evt.Path)
            ? Path.GetFullPath(evt.Path)
            : evt.Filename;

        string sourcePath = fullPath;
        if (!string.IsNullOrWhiteSpace(archivePath) && fullPath.StartsWith(archivePath, StringComparison.OrdinalIgnoreCase))
        {
            sourcePath = Path.GetRelativePath(archivePath, fullPath).Replace('\\', '/');
        }

        string target = !string.IsNullOrWhiteSpace(albumName) && albumName != "AUTO"
            ? albumName
            : "Google Photos";

        string phase = evt.Phase.ToLowerInvariant();
        GooglePhotosSyncItemKind kind;
        string statusText;
        string details;

        if (phase is "completed" or "complete")
        {
            kind = GooglePhotosSyncItemKind.Uploaded;
            statusText = localizer.GetString("StatusUploaded", "已上传");
            details = localizer.GetString("GooglePhotosDetailUploadedSuccess", "成功上传至 Google 相册");
        }
        else if (phase == "skipped")
        {
            kind = GooglePhotosSyncItemKind.Skipped;
            statusText = localizer.GetString("StatusSkipped", "已跳过");
            details = localizer.GetString("GooglePhotosDetailSkippedExists", "云端已存在相同文件 (跳过)");
        }
        else if (phase is "error" or "failed")
        {
            kind = GooglePhotosSyncItemKind.Failed;
            statusText = localizer.GetString("StatusFailed", "失败");
            details = !string.IsNullOrWhiteSpace(evt.Error)
                ? evt.Error
                : localizer.GetString("StatusFailed", "上传失败");
        }
        else
        {
            return;
        }

        var record = new GooglePhotosSyncItemRecord(
            kind,
            sourcePath,
            target,
            fullPath,
            evt.BytesTotal,
            GooglePhotosScopeService.FormatSize(evt.BytesTotal),
            statusText,
            details);

        bool removedFromFailed = false;
        bool updatedExistingFailed = false;

        lock (recordsLock)
        {
            if (kind is GooglePhotosSyncItemKind.Uploaded or GooglePhotosSyncItemKind.Skipped)
            {
                int failedIdx = failedRecords.FindIndex(f => MatchesPath(f, fullPath, sourcePath));
                if (failedIdx >= 0)
                {
                    failedRecords.RemoveAt(failedIdx);
                    removedFromFailed = true;
                    FailedCount = failedRecords.Count;
                }

                if (kind == GooglePhotosSyncItemKind.Uploaded)
                {
                    uploadedRecords.Add(record);
                    if (isRetry) UploadedCount++;
                }
                else
                {
                    skippedRecords.Add(record);
                    if (isRetry) SkippedCount++;
                }
            }
            else
            {
                int failedIdx = failedRecords.FindIndex(f => MatchesPath(f, fullPath, sourcePath));
                if (failedIdx >= 0)
                {
                    failedRecords[failedIdx] = record;
                    updatedExistingFailed = true;
                }
                else
                {
                    failedRecords.Add(record);
                    if (isRetry) FailedCount = failedRecords.Count;
                }

                if (evt.Paths is { Count: > 1 })
                {
                    foreach (string extraPath in evt.Paths.Where(p => !string.IsNullOrWhiteSpace(p) && !string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        string extraSource = string.IsNullOrWhiteSpace(archivePath)
                            ? extraPath
                            : Path.GetRelativePath(archivePath, extraPath);
                        if (failedRecords.FindIndex(f => MatchesPath(f, extraPath, extraSource)) < 0)
                        {
                            failedRecords.Add(new GooglePhotosSyncItemRecord(
                                kind,
                                extraSource,
                                target,
                                extraPath,
                                0,
                                GooglePhotosScopeService.FormatSize(0),
                                statusText,
                                details));
                        }
                    }
                    if (isRetry) FailedCount = failedRecords.Count;
                }
            }
        }

        sink.OnItemProcessed(record, removedFromFailed, updatedExistingFailed, isRetry);
    }

    private static bool MatchesPath(GooglePhotosSyncItemRecord existing, string fullPath, string sourcePath) =>
        string.Equals(existing.FullPath, fullPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(existing.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase);

    private static string ResolveFinalizationPhaseLabel(string stage, IStringLocalizer localizer) => stage switch
    {
        "archiving" => localizer.GetString("GoogleArchivingAlbums", "正在归档相册"),
        "saving_records" => localizer.GetString("GoogleSavingRecords", "正在保存同步记录"),
        "preparing_records" => localizer.GetString("GooglePreparingRecords", "正在整理数据库索引"),
        _ => localizer.GetString("GoogleFinishing", "正在收尾"),
    };

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
