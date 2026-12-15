namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// UI-framework-independent marshaling abstraction replacing direct WPF <c>Dispatcher</c> calls.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>Schedules <paramref name="action"/> on the UI thread without waiting for completion.</summary>
    /// <param name="action">Callback to execute on the UI thread.</param>
    void Post(Action action);

    /// <summary>Executes <paramref name="action"/> on the UI thread and completes when it finishes.</summary>
    /// <param name="action">Callback to execute on the UI thread.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A task that completes when the action has run.</returns>
    Task InvokeAsync(Action action, CancellationToken cancellationToken = default);
}

/// <summary>
/// Synchronous <see cref="IUiDispatcher"/> for headless services and deterministic unit tests.
/// </summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    /// <summary>Gets the shared singleton instance.</summary>
    public static ImmediateUiDispatcher Instance { get; } = new();

    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
    }

    /// <inheritdoc />
    public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        action();
        return Task.CompletedTask;
    }
}
