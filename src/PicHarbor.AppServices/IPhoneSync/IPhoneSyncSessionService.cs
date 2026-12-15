using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;

namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// Callback sink receiving live logs and progress views during an iPhone sync-folder export.
/// </summary>
public interface IIPhoneExportSink
{
    /// <summary>Records a log message.</summary>
    void OnLog(string message);

    /// <summary>Reports pending-merge progress before export starts.</summary>
    void OnPendingMergeProgress(double percent, string text);

    /// <summary>Reports aggregated export progress.</summary>
    void OnExportProgress(IPhoneExportProgressView progress);
}

/// <summary>
/// UI-independent session orchestrator for iPhone sync-folder exports and old-folder merges.
/// </summary>
public sealed class IPhoneSyncSessionService : IDisposable
{
    private readonly IIPhoneSyncEngine engine;
    private readonly IUpdateWorkGate updateWorkGate;
    private CancellationTokenSource? exportCts;

    /// <summary>Creates a new <see cref="IPhoneSyncSessionService"/>.</summary>
    public IPhoneSyncSessionService(IIPhoneSyncEngine engine, IUpdateWorkGate updateWorkGate)
    {
        this.engine = engine;
        this.updateWorkGate = updateWorkGate;
    }

    /// <summary>Requests cancellation of any active export run.</summary>
    public void RequestCancel() => exportCts?.Cancel();

    /// <summary>Merges an old sync folder into a new sync folder immediately.</summary>
    public async Task<IPhoneSyncFolderMergeOutcome> RunImmediateMergeAsync(
        string oldFolder,
        string newFolder,
        IProgress<IPhoneSyncFolderMergeProgress> progress,
        Action<string> onLog,
        CancellationToken cancellationToken = default)
    {
        try
        {
            IPhoneSyncFolderMergeResult result = await engine
                .MergeSyncFolderAsync(oldFolder, newFolder, progress, onLog, cancellationToken)
                .ConfigureAwait(false);
            return new IPhoneSyncFolderMergeOutcome(true, result.CopiedCount, result.SkippedCount, result.FailedCount);
        }
        catch (Exception ex)
        {
            return new IPhoneSyncFolderMergeOutcome(false, ErrorMessage: ex.Message);
        }
    }

    /// <summary>
    /// Runs any pending sync-folder merge recorded for <paramref name="deviceKey"/> and then executes
    /// the incremental iPhone sync-folder export.
    /// </summary>
    public async Task<IPhoneExportOutcome> RunExportAsync(
        string archivePath,
        string deviceKey,
        IPhoneExportConfig config,
        TransferPauseGate pauseGate,
        IIPhoneExportSink sink,
        CancellationToken cancellationToken = default)
    {
        if (updateWorkGate.IsInstalling)
        {
            return new IPhoneExportOutcome(IPhoneExportOutcomeKind.BlockedByUpdateGate);
        }

        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return new IPhoneExportOutcome(IPhoneExportOutcomeKind.ArchiveMissing);
        }

        exportCts?.Dispose();
        exportCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken ct = exportCts.Token;

        sink.OnLog("[INFO] 开始整理并准备 iPhone 专有同步目录...");

        await TryRunPendingSyncFolderMergeAsync(archivePath, deviceKey, sink, ct).ConfigureAwait(false);

        var progress = new DirectProgress<ProgressSnapshot>(s => sink.OnExportProgress(BuildProgressView(s)));

        try
        {
            IPhoneSyncResult result = await Task.Run(
                () => engine.ExportAsync(archivePath, config, progress, sink.OnLog, ct, pauseGate),
                ct).ConfigureAwait(false);

            sink.OnLog($"[SUCCESS] 🎉 同步文件夹已就绪！有效路径: {result.ExportedFolder}");
            sink.OnLog("[INFO] 请在下方「步骤 2」卡片中启动 Apple Devices：左侧选择「照片」并勾选导出的文件夹，点击右下角「同步」完成回传。");

            return new IPhoneExportOutcome(
                IPhoneExportOutcomeKind.Completed,
                result.ExportedFolder,
                result.DeletedCount);
        }
        catch (OperationCanceledException)
        {
            sink.OnLog("[WARN] 同步准备已被用户取消。");
            return new IPhoneExportOutcome(IPhoneExportOutcomeKind.Cancelled);
        }
        catch (Exception ex)
        {
            sink.OnLog($"[ERROR] ❌ 导出过程发生错误: {ex.Message}");
            return new IPhoneExportOutcome(IPhoneExportOutcomeKind.Failed, ErrorMessage: ex.Message);
        }
        finally
        {
            pauseGate.Resume();
        }
    }

    /// <summary>Maps a raw <see cref="ProgressSnapshot"/> into an <see cref="IPhoneExportProgressView"/>.</summary>
    public static IPhoneExportProgressView BuildProgressView(ProgressSnapshot s)
    {
        double pct = s.ByteFraction * 100;
        return new IPhoneExportProgressView(
            pct,
            $"{s.ProcessedFiles} / {s.TotalFiles} ({pct:F1}%)",
            s.CopiedFiles,
            s.SkippedFiles,
            s.FailedFiles,
            Math.Max(0, s.TotalFiles - s.ProcessedFiles),
            s.CurrentBytesPerSecond,
            s.CurrentBytesPerSecond > 0 ? $"{s.CurrentBytesPerSecond / 1024d / 1024d:F1} MB/s" : "--",
            IPhoneSyncScopeService.FormatByteSize(s.ProcessedBytes));
    }

    /// <inheritdoc />
    public void Dispose() => exportCts?.Dispose();

    private async Task TryRunPendingSyncFolderMergeAsync(
        string archivePath,
        string deviceKey,
        IIPhoneExportSink sink,
        CancellationToken ct)
    {
        try
        {
            (string OldFolder, string NewFolder)? pending;
            using (var journal = TransferJournal.OpenReadOnly(archivePath))
            {
                pending = journal.GetPendingSyncFolderMerge(deviceKey);
            }

            if (pending is null)
            {
                return;
            }

            sink.OnLog("[INFO] 检测到待迁移的旧同步目录，先并入新目录再导出…");
            var mergeProgress = new DirectProgress<IPhoneSyncFolderMergeProgress>(p =>
            {
                double fraction = p.TotalBytes > 0 ? (double)p.ProcessedBytes / p.TotalBytes : 0;
                sink.OnPendingMergeProgress(fraction * 100, $"{p.ProcessedFiles} / {p.TotalFiles} ({fraction * 100:F1}%)");
            });

            IPhoneSyncFolderMergeResult result = await engine
                .MergeSyncFolderAsync(pending.Value.OldFolder, pending.Value.NewFolder, mergeProgress, onLog: null, ct)
                .ConfigureAwait(false);
            sink.OnLog($"[SUCCESS] 旧同步目录已并入（复制 {result.CopiedCount}，已存在 {result.SkippedCount}，失败 {result.FailedCount}），继续导出。");

            using var writable = TransferJournal.Open(archivePath);
            writable.ClearPendingSyncFolderMerge(deviceKey);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Keep pending marker so merge retries on next export.
            sink.OnLog($"[WARN] 待迁移合并失败 ({ex.Message})，将在下次导出时重试；本次继续增量导出。");
        }
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
