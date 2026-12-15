using PicHarbor.AppServices.Main;
using PicHarbor.Core.Device;

namespace PicHarbor.Gui.Services;

internal sealed class WpfDeviceProbeSource : IDeviceProbeSource
{
    public static WpfDeviceProbeSource Instance { get; } = new();

    public Task<DeviceProbeResult> ProbeAsync(TimeSpan timeout, CancellationToken ct = default) =>
        DeviceDetector.ProbeAsync(timeout);
}
