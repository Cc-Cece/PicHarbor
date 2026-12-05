using PicHarbor.AppServices.Main;

namespace PicHarbor.Gui.Services;

internal static class MainServiceFactory
{
    public static (IDeviceMonitorService DeviceMonitor, ITransferTaskRegistry TransferRegistry) Create()
    {
        var deviceMonitor = new DeviceMonitorService(
            WpfDeviceProbeSource.Instance,
            WpfStringLocalizer.Instance);
        var transferRegistry = new TransferTaskRegistry(WpfStringLocalizer.Instance);
        return (deviceMonitor, transferRegistry);
    }
}
