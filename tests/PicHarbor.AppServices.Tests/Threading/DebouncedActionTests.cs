using Microsoft.Extensions.Time.Testing;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Threading;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.Threading;

public sealed class DebouncedActionTests
{
    [Fact]
    public void Trigger_fires_once_after_quiet_period_and_coalesces_bursts()
    {
        var clock = new FakeTimeProvider();
        int invocations = 0;

        using var debouncer = new DebouncedAction(
            TimeSpan.FromMilliseconds(800),
            () => invocations++,
            clock,
            ImmediateUiDispatcher.Instance);

        debouncer.Trigger();
        clock.Advance(TimeSpan.FromMilliseconds(500));
        invocations.ShouldBe(0);

        // Second trigger resets the 800ms window.
        debouncer.Trigger();
        clock.Advance(TimeSpan.FromMilliseconds(799));
        invocations.ShouldBe(0);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        invocations.ShouldBe(1);

        // Does not repeat without another trigger.
        clock.Advance(TimeSpan.FromSeconds(5));
        invocations.ShouldBe(1);
    }

    [Fact]
    public void Cancel_prevents_pending_invocation()
    {
        var clock = new FakeTimeProvider();
        int invocations = 0;

        using var debouncer = new DebouncedAction(
            TimeSpan.FromMilliseconds(800),
            () => invocations++,
            clock,
            ImmediateUiDispatcher.Instance);

        debouncer.Trigger();
        clock.Advance(TimeSpan.FromMilliseconds(400));
        debouncer.Cancel();
        clock.Advance(TimeSpan.FromSeconds(2));

        invocations.ShouldBe(0);
    }

    [Fact]
    public void Dispose_prevents_pending_and_subsequent_invocations()
    {
        var clock = new FakeTimeProvider();
        int invocations = 0;

        var debouncer = new DebouncedAction(
            TimeSpan.FromMilliseconds(800),
            () => invocations++,
            clock,
            ImmediateUiDispatcher.Instance);

        debouncer.Trigger();
        debouncer.Dispose();
        debouncer.Trigger();
        clock.Advance(TimeSpan.FromSeconds(2));

        invocations.ShouldBe(0);
    }

    [Fact]
    public void Trigger_marshals_callback_through_ui_dispatcher()
    {
        var clock = new FakeTimeProvider();
        int dispatchedCount = 0;
        int callbackCount = 0;

        var dispatcher = new RecordingDispatcher(() => dispatchedCount++);
        using var debouncer = new DebouncedAction(
            TimeSpan.FromMilliseconds(300),
            () => callbackCount++,
            clock,
            dispatcher);

        debouncer.Trigger();
        clock.Advance(TimeSpan.FromMilliseconds(300));

        dispatchedCount.ShouldBe(1);
        callbackCount.ShouldBe(1);
    }

    private sealed class RecordingDispatcher(Action onPost) : IUiDispatcher
    {
        public void Post(Action action)
        {
            onPost();
            action();
        }

        public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
        {
            onPost();
            action();
            return Task.CompletedTask;
        }
    }
}
