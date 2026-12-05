using PicHarbor.Core.Device;

namespace PicHarbor.AppServices.Main;

/// <summary>
/// Platform seam for probing attached physical devices.
/// </summary>
public interface IDeviceProbeSource
{
    /// <summary>Probes for a connected device within the given timeout.</summary>
    Task<DeviceProbeResult> ProbeAsync(TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>
/// Aggregated connection status snapshot produced by <see cref="IDeviceMonitorService"/>.
/// </summary>
public sealed record DeviceMonitorSnapshot(
    DeviceProbeStatus Status,
    bool IsConnected,
    string? Udid,
    string? DeviceName,
    string? ProductType,
    string StatusText);

/// <summary>
/// Periodic device presence monitor and connection-state aggregator.
/// </summary>
public interface IDeviceMonitorService : IDisposable
{
    /// <summary>Most recent device status snapshot.</summary>
    DeviceMonitorSnapshot Current { get; }

    /// <summary>Raised whenever a probe completes and updates <see cref="Current"/>.</summary>
    event EventHandler<DeviceMonitorSnapshot>? StatusChanged;

    /// <summary>Starts periodic polling.</summary>
    void Start();

    /// <summary>Stops periodic polling.</summary>
    void Stop();

    /// <summary>Runs an immediate device probe and updates <see cref="Current"/>.</summary>
    Task<DeviceMonitorSnapshot> RefreshAsync(CancellationToken ct = default);

    /// <summary>Reformats the current status text after a UI language change without re-probing hardware.</summary>
    DeviceMonitorSnapshot ReformatCurrentStatus();
}
