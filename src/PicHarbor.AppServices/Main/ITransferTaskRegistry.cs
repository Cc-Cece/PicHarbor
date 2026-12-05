namespace PicHarbor.AppServices.Main;

/// <summary>
/// Point-in-time state sampled from one registered transfer task source.
/// </summary>
public sealed record TransferTaskSnapshot(
    string Key,
    bool IsRunning,
    bool IsPaused,
    bool IsPausing,
    bool SupportsPause,
    bool SupportsResume,
    string Title,
    double Progress,
    string ProgressText,
    string SpeedText,
    double SpeedBytesPerSecond,
    int RemainingFilesCount,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    string CopiedLabel,
    string CopiedDetailsLabel,
    string? RunningStateText = null,
    bool IsProgressIndeterminate = false,
    bool CanRetryFailed = false,
    string RetryFailedLabel = "",
    string? SkippedLabel = null,
    string? EndedStateText = null,
    bool ForceVisible = false);

/// <summary>
/// Evaluated bookkeeping state for a single transfer task card.
/// </summary>
public sealed record TransferTaskCardState(
    string Key,
    string Title,
    bool IsRunning,
    bool IsPaused,
    bool IsPausing,
    bool CanStop,
    bool CanPause,
    bool CanResume,
    bool HasRun,
    bool Dismissed,
    bool IsShown,
    double Progress,
    string ProgressText,
    string SpeedText,
    string StateText,
    string ResultText,
    string CopiedDetailsLabel,
    bool IsProgressIndeterminate,
    bool CanRetryFailed,
    string RetryFailedLabel,
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    bool JustStarted,
    bool JustFinished,
    string? TelemetryBatchId);

/// <summary>
/// Aggregated shell-level summary across all registered transfer tasks.
/// </summary>
public sealed record TransferTasksSummary(
    bool IsAnyRunning,
    bool HasVisibleCard,
    double TotalSpeedBytesPerSecond,
    string TotalSpeedText,
    bool HasRunningRemainingCount,
    int TotalRemainingFiles,
    string TotalRemainingFilesText,
    IReadOnlyList<TransferTaskCardState> Cards);

/// <summary>
/// Registry tracking active transfer tasks and aggregating their progress and visibility for the shell.
/// </summary>
public interface ITransferTaskRegistry
{
    /// <summary>Ordered list of registered task keys.</summary>
    IReadOnlyList<string> RegisteredKeys { get; }

    /// <summary>Most recently computed aggregate summary.</summary>
    TransferTasksSummary Current { get; }

    /// <summary>Raised whenever <see cref="Refresh"/> or <see cref="Dismiss"/> updates <see cref="Current"/>.</summary>
    event EventHandler<TransferTasksSummary>? SummaryChanged;

    /// <summary>Registers (or replaces) a transfer task snapshot provider under <paramref name="key"/>.</summary>
    void Register(string key, Func<TransferTaskSnapshot> snapshotProvider);

    /// <summary>Unregisters a transfer task by key.</summary>
    bool Unregister(string key);

    /// <summary>Samples all registered tasks and computes the updated aggregate summary.</summary>
    TransferTasksSummary Refresh();

    /// <summary>Dismisses a completed task card if it is not currently stoppable (running or paused).</summary>
    bool Dismiss(string key);
}
