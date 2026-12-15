using PicHarbor.Core.Android;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;

namespace PicHarbor.Server.Tasks;

public interface IIPhoneSyncRunner
{
    Task<IPhoneSyncResult> ExportAsync(
        string archiveRoot,
        IPhoneExportConfig config,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        Action<TaskTransferItem>? onItem,
        CancellationToken ct);
}

public interface IAndroidSyncRunner
{
    Task<AndroidSyncResult> SyncAsync(
        string archiveRoot,
        AndroidSyncConfig config,
        bool confirmIdentityMismatch,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        Action<TaskTransferItem>? onItem,
        CancellationToken ct);
}

public sealed class CoreIPhoneSyncRunner : IIPhoneSyncRunner
{
    public Task<IPhoneSyncResult> ExportAsync(
        string archiveRoot,
        IPhoneExportConfig config,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        Action<TaskTransferItem>? onItem,
        CancellationToken ct)
    {
        Action<string>? onLog = onItem is null
            ? null
            : msg =>
            {
                const string copiedPrefix = "[iPhoneSync] Copied: ";
                const string failedPrefix = "[iPhoneSync] ❌ Failed to copy ";
                const string missingPrefix = "[iPhoneSync] ⚠️ Source file missing: ";
                if (msg.StartsWith(copiedPrefix, StringComparison.Ordinal))
                {
                    string rel = msg[copiedPrefix.Length..].Trim();
                    onItem(new TaskTransferItem("copied", rel, rel, Path.GetFileName(rel), 0, "", null));
                }
                else if (msg.StartsWith(failedPrefix, StringComparison.Ordinal))
                {
                    string rest = msg[failedPrefix.Length..].Trim();
                    int colonIdx = rest.IndexOf(':');
                    string rel = colonIdx > 0 ? rest[..colonIdx].Trim() : rest;
                    string detail = colonIdx > 0 ? rest[(colonIdx + 1)..].Trim() : rest;
                    onItem(new TaskTransferItem("failed", rel, rel, Path.GetFileName(rel), 0, "", detail));
                }
                else if (msg.StartsWith(missingPrefix, StringComparison.Ordinal))
                {
                    string rel = msg[missingPrefix.Length..].Trim();
                    onItem(new TaskTransferItem("failed", rel, rel, Path.GetFileName(rel), 0, "", "Source file missing"));
                }
            };

        return IPhoneSyncEngine.ExportAsync(
            pcDestinationRoot: archiveRoot,
            config: config,
            progress: progress,
            onLog: onLog,
            cancellationToken: ct,
            pauseGate: pauseGate);
    }
}

public sealed class CoreAndroidSyncRunner : IAndroidSyncRunner
{
    public Task<AndroidSyncResult> SyncAsync(
        string archiveRoot,
        AndroidSyncConfig config,
        bool confirmIdentityMismatch,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        Action<TaskTransferItem>? onItem,
        CancellationToken ct)
    {
        Action<string, string, long, CopyStatus, string?>? onItemOutcome = onItem is null
            ? null
            : (sourceRel, targetPath, sizeBytes, status, details) =>
            {
                string statusText = status switch
                {
                    CopyStatus.Copied => "copied",
                    CopyStatus.Skipped => "skipped",
                    _ => "failed"
                };

                onItem(new TaskTransferItem(
                    Status: statusText,
                    SourcePath: sourceRel,
                    TargetPath: targetPath,
                    FileName: Path.GetFileName(sourceRel),
                    SizeBytes: sizeBytes,
                    SizeText: ByteSize.Humanize(sizeBytes),
                    Details: details));
            };

        return AndroidSyncEngine.SyncAsync(
            pcDestinationRoot: archiveRoot,
            config: config,
            confirmIdentity: _ => confirmIdentityMismatch,
            progressTarget: progress,
            onLog: null,
            onItemOutcome: onItemOutcome,
            cancellationToken: ct,
            pauseGate: pauseGate);
    }
}
