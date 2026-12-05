using System.Globalization;
using PicHarbor.AppServices.Abstractions;

namespace PicHarbor.AppServices.Main;

/// <summary>
/// Default <see cref="ITransferTaskRegistry"/> implementation maintaining per-task run/dismiss/batch
/// bookkeeping and shell-level speed/remaining/visibility aggregation.
/// </summary>
public sealed class TransferTaskRegistry : ITransferTaskRegistry
{
    private sealed class TaskEntry(string key, Func<TransferTaskSnapshot> provider)
    {
        public string Key { get; } = key;
        public Func<TransferTaskSnapshot> Provider { get; set; } = provider;
        public bool WasRunning { get; set; }
        public bool HasRun { get; set; }
        public bool Dismissed { get; set; }
        public bool LastCanStop { get; set; }
        public string? TelemetryBatchId { get; set; }
        public TransferTaskCardState? LastCard { get; set; }
    }

    private readonly IStringLocalizer localizer;
    private readonly List<TaskEntry> entries = new();
    private readonly Dictionary<string, TaskEntry> byKey = new(StringComparer.Ordinal);
    private TransferTasksSummary current;

    /// <summary>Creates a transfer task registry using the given string localizer.</summary>
    public TransferTaskRegistry(IStringLocalizer localizer)
    {
        this.localizer = localizer;
        current = EmptySummary();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> RegisteredKeys => entries.Select(e => e.Key).ToList();

    /// <inheritdoc />
    public TransferTasksSummary Current => current;

    /// <inheritdoc />
    public event EventHandler<TransferTasksSummary>? SummaryChanged;

    /// <inheritdoc />
    public void Register(string key, Func<TransferTaskSnapshot> snapshotProvider)
    {
        if (byKey.TryGetValue(key, out TaskEntry? existing))
        {
            existing.Provider = snapshotProvider;
            return;
        }

        var entry = new TaskEntry(key, snapshotProvider);
        entries.Add(entry);
        byKey[key] = entry;
    }

    /// <inheritdoc />
    public bool Unregister(string key)
    {
        if (!byKey.Remove(key, out TaskEntry? existing))
        {
            return false;
        }

        entries.Remove(existing);
        return true;
    }

    /// <inheritdoc />
    public TransferTasksSummary Refresh()
    {
        var cards = new List<TransferTaskCardState>(entries.Count);
        bool anyRunning = false;
        bool anyVisible = false;
        double totalSpeedBytes = 0;
        int totalRemaining = 0;

        string stateRunningDefault = localizer.GetString("TaskStateRunning", "进行中");
        string stateEndedFailed = localizer.GetString("TaskStateEndedFailed", "已结束，有失败");
        string stateEnded = localizer.GetString("TaskStateEnded", "已结束");
        string statePaused = localizer.GetString("TaskPaused", "已暂停");
        string statePausing = localizer.GetString("TaskPausing", "正在暂停（等待当前文件完成）");
        string resultFmt = localizer.GetString("FmtTaskResult", "{0} {1:N0} · {2} {3:N0} · {4} {5:N0}");
        string skippedLabel = localizer.GetString("TaskSkipped", "已跳过");
        string failedLabel = localizer.GetString("TaskFailed", "失败");

        foreach (TaskEntry entry in entries)
        {
            TransferTaskSnapshot snap = entry.Provider();
            bool running = snap.IsRunning;
            bool paused = snap.IsPaused;
            bool pausing = snap.IsPausing;

            bool justStarted = running && !entry.WasRunning;
            bool justFinished = !running && entry.WasRunning;
            if (justStarted)
            {
                entry.TelemetryBatchId = Guid.NewGuid().ToString();
            }

            if (running)
            {
                entry.HasRun = true;
                entry.Dismissed = false;
                anyRunning = true;
                totalRemaining += Math.Max(0, snap.RemainingFilesCount);
                if (!paused)
                {
                    totalSpeedBytes += snap.SpeedBytesPerSecond;
                }
            }
            else if (snap.ForceVisible && !entry.Dismissed)
            {
                entry.HasRun = true;
            }

            entry.WasRunning = running;

            bool canStop = running || paused;
            bool canPause = running && !paused && !pausing && snap.SupportsPause;
            bool canResume = paused && snap.SupportsResume;
            bool isShown = running || paused || (entry.HasRun && !entry.Dismissed);
            entry.LastCanStop = canStop;

            if (isShown)
            {
                anyVisible = true;
            }

            string speedText = running
                ? (paused ? "--" : (string.IsNullOrWhiteSpace(snap.SpeedText) ? "--" : snap.SpeedText))
                : "--";

            string stateText = paused
                ? statePaused
                : pausing
                    ? statePausing
                    : running
                        ? snap.RunningStateText ?? stateRunningDefault
                        : !string.IsNullOrWhiteSpace(snap.EndedStateText)
                            ? snap.EndedStateText!
                            : snap.FailedCount > 0
                                ? stateEndedFailed
                                : stateEnded;

            string resultText = string.Format(
                CultureInfo.CurrentCulture,
                resultFmt,
                snap.CopiedLabel,
                snap.CopiedCount,
                snap.SkippedLabel ?? skippedLabel,
                snap.SkippedCount,
                failedLabel,
                snap.FailedCount);

            var card = new TransferTaskCardState(
                Key: snap.Key,
                Title: snap.Title,
                IsRunning: running,
                IsPaused: paused,
                IsPausing: pausing,
                CanStop: canStop,
                CanPause: canPause,
                CanResume: canResume,
                HasRun: entry.HasRun,
                Dismissed: entry.Dismissed,
                IsShown: isShown,
                Progress: snap.Progress,
                ProgressText: string.IsNullOrWhiteSpace(snap.ProgressText) ? "" : snap.ProgressText,
                SpeedText: speedText,
                StateText: stateText,
                ResultText: resultText,
                CopiedDetailsLabel: snap.CopiedDetailsLabel,
                IsProgressIndeterminate: snap.IsProgressIndeterminate,
                CanRetryFailed: snap.CanRetryFailed,
                RetryFailedLabel: snap.RetryFailedLabel,
                CopiedCount: snap.CopiedCount,
                SkippedCount: snap.SkippedCount,
                FailedCount: snap.FailedCount,
                JustStarted: justStarted,
                JustFinished: justFinished,
                TelemetryBatchId: entry.TelemetryBatchId);

            entry.LastCard = card;
            cards.Add(card);
        }

        current = new TransferTasksSummary(
            IsAnyRunning: anyRunning,
            HasVisibleCard: anyVisible,
            TotalSpeedBytesPerSecond: totalSpeedBytes,
            TotalSpeedText: FormatTotalSpeed(totalSpeedBytes),
            HasRunningRemainingCount: anyRunning,
            TotalRemainingFiles: totalRemaining,
            TotalRemainingFilesText: anyRunning ? totalRemaining.ToString("N0", CultureInfo.CurrentCulture) : "--",
            Cards: cards);

        SummaryChanged?.Invoke(this, current);
        return current;
    }

    /// <inheritdoc />
    public bool Dismiss(string key)
    {
        if (!byKey.TryGetValue(key, out TaskEntry? entry) || entry.LastCanStop)
        {
            return false;
        }

        entry.Dismissed = true;
        if (entry.LastCard is not null)
        {
            entry.LastCard = entry.LastCard with { Dismissed = true, IsShown = false };
        }

        List<TransferTaskCardState> updatedCards = entries
            .Where(e => e.LastCard is not null)
            .Select(e => e.LastCard!)
            .ToList();

        current = current with
        {
            HasVisibleCard = updatedCards.Any(c => c.IsShown),
            Cards = updatedCards
        };

        SummaryChanged?.Invoke(this, current);
        return true;
    }

    /// <summary>Formats aggregate throughput bytes/sec into a shell-friendly speed string.</summary>
    public static string FormatTotalSpeed(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "0.0 MB/s";
        }

        double megabytes = bytesPerSecond / 1024d / 1024d;
        if (megabytes >= 0.05)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{megabytes:F1} MB/s");
        }

        return string.Create(CultureInfo.CurrentCulture, $"{bytesPerSecond / 1024d:F0} KB/s");
    }

    private static TransferTasksSummary EmptySummary() =>
        new(
            IsAnyRunning: false,
            HasVisibleCard: false,
            TotalSpeedBytesPerSecond: 0,
            TotalSpeedText: "0.0 MB/s",
            HasRunningRemainingCount: false,
            TotalRemainingFiles: 0,
            TotalRemainingFilesText: "--",
            Cards: Array.Empty<TransferTaskCardState>());
}
