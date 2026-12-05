using PicHarbor.AppServices.Abstractions;

namespace PicHarbor.AppServices.Threading;

/// <summary>
/// UI-independent debounce helper backed by <see cref="TimeProvider"/> instead of WPF <c>DispatcherTimer</c>.
/// Resets the countdown on every <see cref="Trigger"/> call and executes the callback once after the quiet period.
/// </summary>
public sealed class DebouncedAction : IDisposable
{
    private readonly object gate = new();
    private readonly TimeSpan delay;
    private readonly Action callback;
    private readonly IUiDispatcher? dispatcher;
    private readonly ITimer timer;
    private bool disposed;

    /// <summary>Creates a debounced action that runs <paramref name="callback"/> after <paramref name="delay"/> of quiet.</summary>
    /// <param name="delay">Debounce quiet duration (must be non-negative).</param>
    /// <param name="callback">Callback executed when the debounce window elapses.</param>
    /// <param name="timeProvider">Optional <see cref="TimeProvider"/> (defaults to <see cref="TimeProvider.System"/>; injectable for deterministic tests).</param>
    /// <param name="dispatcher">Optional <see cref="IUiDispatcher"/> to marshal execution back to the UI thread.</param>
    public DebouncedAction(
        TimeSpan delay,
        Action callback,
        TimeProvider? timeProvider = null,
        IUiDispatcher? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay), "Delay cannot be negative.");
        }

        this.delay = delay;
        this.callback = callback;
        this.dispatcher = dispatcher;
        timer = (timeProvider ?? TimeProvider.System).CreateTimer(
            OnTimerElapsed,
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);
    }

    /// <summary>Starts or restarts the debounce timer.</summary>
    public void Trigger()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Cancels any pending scheduled execution without disposing the timer.</summary>
    public void Cancel()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Dispose();
        }
    }

    private void OnTimerElapsed(object? state)
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
        }

        if (dispatcher is not null)
        {
            dispatcher.Post(ExecuteIfAlive);
        }
        else
        {
            ExecuteIfAlive();
        }
    }

    private void ExecuteIfAlive()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }
        }

        callback();
    }
}
