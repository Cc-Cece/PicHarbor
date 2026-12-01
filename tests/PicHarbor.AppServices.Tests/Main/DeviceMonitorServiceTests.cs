using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Main;
using PicHarbor.Core.Device;
using Xunit;

namespace PicHarbor.AppServices.Tests.Main;

public sealed class DeviceMonitorServiceTests
{
    [Fact]
    public async Task RefreshAsync_MapsConnectedTrustDriverAndDisconnectedStates()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new FakeProbeSource();
        var localizer = new FakeLocalizer();
        using var monitor = new DeviceMonitorService(source, localizer);

        source.NextResult = new DeviceProbeResult(
            DeviceProbeStatus.Connected,
            new DeviceInfo("UDID-123", "My iPhone", "iPhone16,1"));
        DeviceMonitorSnapshot connected = await monitor.RefreshAsync(ct);
        Assert.True(connected.IsConnected);
        Assert.Equal("UDID-123", connected.Udid);
        Assert.Equal("My iPhone", connected.DeviceName);
        Assert.Equal("已连接: My iPhone (iPhone16,1)", connected.StatusText);

        source.NextResult = new DeviceProbeResult(DeviceProbeStatus.TrustRequired);
        DeviceMonitorSnapshot trust = await monitor.RefreshAsync(ct);
        Assert.False(trust.IsConnected);
        Assert.Contains("信任", trust.StatusText);

        source.NextResult = new DeviceProbeResult(DeviceProbeStatus.DriverServiceUnavailable);
        DeviceMonitorSnapshot driver = await monitor.RefreshAsync(ct);
        Assert.False(driver.IsConnected);
        Assert.Contains("iTunes", driver.StatusText);

        source.NextResult = new DeviceProbeResult(DeviceProbeStatus.NotConnected);
        DeviceMonitorSnapshot disconnected = await monitor.RefreshAsync(ct);
        Assert.False(disconnected.IsConnected);
        Assert.Contains("USB/AFC", disconnected.StatusText);
    }

    [Fact]
    public async Task StartAndStop_PollsOnTimerAndRaisesStatusChanged()
    {
        var source = new FakeProbeSource
        {
            NextResult = new DeviceProbeResult(
                DeviceProbeStatus.Connected,
                new DeviceInfo("UDID-1", "Phone", null))
        };
        var time = new ManualTimeProvider();
        using var monitor = new DeviceMonitorService(
            source,
            new FakeLocalizer(),
            timeProvider: time,
            pollInterval: TimeSpan.FromSeconds(2));

        var received = new TaskCompletionSource<DeviceMonitorSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.StatusChanged += (_, snap) => received.TrySetResult(snap);

        monitor.Start();
        time.FireAllTimers();

        DeviceMonitorSnapshot snap = await received.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(snap.IsConnected);
        Assert.Equal(1, source.ProbeCalls);

        monitor.Stop();
        time.FireAllTimers();
        Assert.Equal(1, source.ProbeCalls);
    }

    [Fact]
    public async Task RefreshAsync_SkipsOverlappingProbeWhileInFlight()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource<DeviceProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeProbeSource { PendingTask = gate.Task };
        using var monitor = new DeviceMonitorService(source, new FakeLocalizer());

        Task<DeviceMonitorSnapshot> first = monitor.RefreshAsync(ct);
        DeviceMonitorSnapshot overlapped = await monitor.RefreshAsync(ct);
        Assert.False(overlapped.IsConnected);
        Assert.Equal(1, source.ProbeCalls);

        gate.SetResult(new DeviceProbeResult(DeviceProbeStatus.Connected, new DeviceInfo("UDID-2", "iPhone", null)));
        DeviceMonitorSnapshot finished = await first;
        Assert.True(finished.IsConnected);
    }

    [Fact]
    public async Task ReformatCurrentStatus_UpdatesLocalizedTextWithoutReprobing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var source = new FakeProbeSource
        {
            NextResult = new DeviceProbeResult(DeviceProbeStatus.NotConnected)
        };
        var localizer = new FakeLocalizer();
        using var monitor = new DeviceMonitorService(source, localizer);

        await monitor.RefreshAsync(ct);
        Assert.Equal(1, source.ProbeCalls);

        localizer.Overrides["DeviceDisconnected"] = "No iPhone detected";
        DeviceMonitorSnapshot reformatted = monitor.ReformatCurrentStatus();
        Assert.Equal("No iPhone detected", reformatted.StatusText);
        Assert.Equal(1, source.ProbeCalls);
    }

    private sealed class FakeProbeSource : IDeviceProbeSource
    {
        public int ProbeCalls { get; private set; }
        public DeviceProbeResult NextResult { get; set; } = new(DeviceProbeStatus.NotConnected);
        public Task<DeviceProbeResult>? PendingTask { get; set; }

        public Task<DeviceProbeResult> ProbeAsync(TimeSpan timeout, CancellationToken ct = default)
        {
            ProbeCalls++;
            if (PendingTask is not null)
            {
                return PendingTask;
            }

            return Task.FromResult(NextResult);
        }
    }

    private sealed class FakeLocalizer : IStringLocalizer
    {
        public Dictionary<string, string> Overrides { get; } = new(StringComparer.Ordinal);

        public string GetString(string key, string fallback) =>
            Overrides.TryGetValue(key, out string? value) ? value : fallback;
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> timers = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, timers);
            timers.Add(timer);
            return timer;
        }

        public void FireAllTimers()
        {
            foreach (ManualTimer timer in timers.ToList())
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(TimerCallback callback, object? state, List<ManualTimer> owner) : ITimer
        {
            private bool disposed;

            public void Fire()
            {
                if (!disposed)
                {
                    callback(state);
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => !disposed;

            public void Dispose()
            {
                disposed = true;
                owner.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
