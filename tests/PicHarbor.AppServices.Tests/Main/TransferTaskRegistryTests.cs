using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Main;
using Xunit;

namespace PicHarbor.AppServices.Tests.Main;

public sealed class TransferTaskRegistryTests
{
    private static TransferTaskSnapshot Snapshot(
        string key,
        bool running = false,
        bool paused = false,
        bool pausing = false,
        double speedBytes = 0,
        int remaining = 0,
        int copied = 0,
        int skipped = 0,
        int failed = 0,
        string? runningState = null) =>
        new(
            Key: key,
            IsRunning: running,
            IsPaused: paused,
            IsPausing: pausing,
            SupportsPause: true,
            SupportsResume: true,
            Title: key,
            Progress: running ? 50 : 100,
            ProgressText: running ? "50%" : "100%",
            SpeedText: speedBytes > 0 ? "10 MB/s" : "",
            SpeedBytesPerSecond: speedBytes,
            RemainingFilesCount: remaining,
            CopiedCount: copied,
            SkippedCount: skipped,
            FailedCount: failed,
            CopiedLabel: "已复制",
            CopiedDetailsLabel: "已复制明细",
            RunningStateText: runningState);

    [Fact]
    public void RegisterAndUnregister_MaintainsOrderAndAggregatesRunningMetrics()
    {
        var registry = new TransferTaskRegistry(new PassthroughLocalizer());
        TransferTaskSnapshot iphone = Snapshot("iphone-backup", running: true, speedBytes: 10 * 1024 * 1024, remaining: 12);
        TransferTaskSnapshot android = Snapshot("android-backup", running: true, paused: true, speedBytes: 5 * 1024 * 1024, remaining: 8);

        registry.Register("iphone-backup", () => iphone);
        registry.Register("android-backup", () => android);

        Assert.Equal(new[] { "iphone-backup", "android-backup" }, registry.RegisteredKeys);

        TransferTasksSummary summary = registry.Refresh();

        Assert.True(summary.IsAnyRunning);
        Assert.True(summary.HasVisibleCard);
        // Paused task speed is excluded from aggregate throughput, while remaining count includes all running tasks.
        Assert.Equal(10 * 1024 * 1024, summary.TotalSpeedBytesPerSecond);
        Assert.Equal("10.0 MB/s", summary.TotalSpeedText);
        Assert.Equal(20, summary.TotalRemainingFiles);
        Assert.Equal("20", summary.TotalRemainingFilesText);

        Assert.True(registry.Unregister("android-backup"));
        Assert.Equal(new[] { "iphone-backup" }, registry.RegisteredKeys);
    }

    [Fact]
    public void Refresh_TracksStartFinishTransitionsBatchIdsAndDismissal()
    {
        var registry = new TransferTaskRegistry(new PassthroughLocalizer());
        TransferTaskSnapshot state = Snapshot("google", running: false);
        registry.Register("google", () => state);

        TransferTasksSummary idle = registry.Refresh();
        Assert.False(idle.IsAnyRunning);
        Assert.False(idle.HasVisibleCard);
        Assert.Equal("--", idle.TotalRemainingFilesText);
        Assert.False(idle.Cards[0].JustStarted);
        Assert.False(idle.Cards[0].JustFinished);

        // Start run 1
        state = Snapshot("google", running: true, speedBytes: 20 * 1024, remaining: 3, copied: 1);
        TransferTasksSummary started = registry.Refresh();
        Assert.True(started.Cards[0].JustStarted);
        Assert.False(started.Cards[0].JustFinished);
        Assert.NotNull(started.Cards[0].TelemetryBatchId);
        Assert.Equal("20 KB/s", started.TotalSpeedText);
        string firstBatchId = started.Cards[0].TelemetryBatchId!;

        // Cannot dismiss while running
        Assert.False(registry.Dismiss("google"));

        // Finish run 1 with 1 failure
        state = Snapshot("google", running: false, copied: 2, failed: 1);
        TransferTasksSummary finished = registry.Refresh();
        Assert.False(finished.IsAnyRunning);
        Assert.True(finished.HasVisibleCard);
        Assert.False(finished.Cards[0].JustStarted);
        Assert.True(finished.Cards[0].JustFinished);
        Assert.Equal("已结束，有失败", finished.Cards[0].StateText);

        // Dismiss succeeds once finished
        Assert.True(registry.Dismiss("google"));
        Assert.False(registry.Current.HasVisibleCard);
        Assert.False(registry.Current.Cards[0].IsShown);

        // Starting a new run clears dismissal and issues a new batch id
        state = Snapshot("google", running: true, remaining: 1);
        TransferTasksSummary restarted = registry.Refresh();
        Assert.True(restarted.HasVisibleCard);
        Assert.True(restarted.Cards[0].JustStarted);
        Assert.False(restarted.Cards[0].Dismissed);
        Assert.NotEqual(firstBatchId, restarted.Cards[0].TelemetryBatchId);
    }

    private sealed class PassthroughLocalizer : IStringLocalizer
    {
        public string GetString(string key, string fallback) => fallback;
    }
}
