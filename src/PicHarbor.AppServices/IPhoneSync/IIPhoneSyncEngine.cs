using PicHarbor.Core.iPhone;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;

namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// Testable instance abstraction over <see cref="IPhoneSyncEngine"/> and <see cref="IPhoneSyncFolderMaintenanceService"/>.
/// </summary>
public interface IIPhoneSyncEngine
{
    /// <summary>Exports filtered archive media into the iPhone sync directory.</summary>
    Task<IPhoneSyncResult> ExportAsync(
        string archivePath,
        IPhoneExportConfig config,
        IProgress<ProgressSnapshot>? progress,
        Action<string>? onLog,
        CancellationToken cancellationToken,
        TransferPauseGate? pauseGate);

    /// <summary>Merges files from an old iPhone sync directory into a new sync directory.</summary>
    Task<IPhoneSyncFolderMergeResult> MergeSyncFolderAsync(
        string oldFolder,
        string newFolder,
        IProgress<IPhoneSyncFolderMergeProgress>? progress,
        Action<string>? onLog,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Production <see cref="IIPhoneSyncEngine"/> delegating to <see cref="IPhoneSyncEngine"/> and <see cref="IPhoneSyncFolderMaintenanceService"/>.
/// </summary>
public sealed class IPhoneSyncEngineAdapter : IIPhoneSyncEngine
{
    /// <inheritdoc />
    public Task<IPhoneSyncResult> ExportAsync(
        string archivePath,
        IPhoneExportConfig config,
        IProgress<ProgressSnapshot>? progress,
        Action<string>? onLog,
        CancellationToken cancellationToken,
        TransferPauseGate? pauseGate) =>
        IPhoneSyncEngine.ExportAsync(archivePath, config, progress, onLog, cancellationToken, pauseGate: pauseGate);

    /// <inheritdoc />
    public Task<IPhoneSyncFolderMergeResult> MergeSyncFolderAsync(
        string oldFolder,
        string newFolder,
        IProgress<IPhoneSyncFolderMergeProgress>? progress,
        Action<string>? onLog,
        CancellationToken cancellationToken = default) =>
        IPhoneSyncFolderMaintenanceService.MergeSyncFolderAsync(oldFolder, newFolder, progress, onLog, cancellationToken);
}
