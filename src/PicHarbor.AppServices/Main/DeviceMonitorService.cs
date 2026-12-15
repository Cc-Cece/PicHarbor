using System.Globalization;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Device;

namespace PicHarbor.AppServices.Main;

/// <summary>
/// Default <see cref="IDeviceMonitorService"/> driven by <see cref="TimeProvider"/> and <see cref="IDeviceProbeSource"/>.
/// </summary>
public sealed class DeviceMonitorService : IDeviceMonitorService
{
    /// <summary>Default interval between periodic device probes.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Default per-probe timeout.</summary>
    public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(1);

    private readonly IDeviceProbeSource probeSource;
    private readonly IStringLocalizer localizer;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan pollInterval;
    private readonly TimeSpan probeTimeout;

    private ITimer? pollTimer;
    private int probeInFlight;
    private bool disposed;
    private DeviceProbeResult lastRawResult = new(DeviceProbeStatus.NotConnected, null, null);
    private DeviceMonitorSnapshot current;

    /// <summary>Creates a device monitor using the given probe source and localizer.</summary>
    public DeviceMonitorService(
        IDeviceProbeSource probeSource,
        IStringLocalizer localizer,
        TimeProvider? timeProvider = null,
        TimeSpan? pollInterval = null,
        TimeSpan? probeTimeout = null)
    {
        this.probeSource = probeSource;
        this.localizer = localizer;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.pollInterval = pollInterval ?? DefaultPollInterval;
        this.probeTimeout = probeTimeout ?? DefaultProbeTimeout;
        current = BuildSnapshot(lastRawResult);
    }

    /// <inheritdoc />
    public DeviceMonitorSnapshot Current => current;

    /// <inheritdoc />
    public event EventHandler<DeviceMonitorSnapshot>? StatusChanged;

    /// <inheritdoc />
    public void Start()
    {
        if (disposed || pollTimer is not null)
        {
            return;
        }

        pollTimer = timeProvider.CreateTimer(OnTimerTick, null, pollInterval, pollInterval);
    }

    /// <inheritdoc />
    public void Stop()
    {
        pollTimer?.Dispose();
        pollTimer = null;
    }

    /// <inheritdoc />
    public async Task<DeviceMonitorSnapshot> RefreshAsync(CancellationToken ct = default)
    {
        if (disposed)
        {
            return current;
        }

        if (Interlocked.CompareExchange(ref probeInFlight, 1, 0) != 0)
        {
            return current;
        }

        try
        {
            DeviceProbeResult result = await probeSource.ProbeAsync(probeTimeout, ct).ConfigureAwait(false);
            lastRawResult = result;
            DeviceMonitorSnapshot snapshot = BuildSnapshot(result);
            current = snapshot;
            StatusChanged?.Invoke(this, snapshot);
            return snapshot;
        }
        finally
        {
            Interlocked.Exchange(ref probeInFlight, 0);
        }
    }

    /// <inheritdoc />
    public DeviceMonitorSnapshot ReformatCurrentStatus()
    {
        DeviceMonitorSnapshot snapshot = BuildSnapshot(lastRawResult);
        current = snapshot;
        return snapshot;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Stop();
    }

    private void OnTimerTick(object? state)
    {
        if (!disposed)
        {
            _ = RefreshAsync();
        }
    }

    private DeviceMonitorSnapshot BuildSnapshot(DeviceProbeResult result)
    {
        if (result.Status == DeviceProbeStatus.Connected && result.Device is { } device)
        {
            string name = string.IsNullOrWhiteSpace(device.Name) ? "iPhone" : device.Name;
            string model = string.IsNullOrWhiteSpace(device.ProductType) ? "" : $" ({device.ProductType})";
            string text = string.Format(
                CultureInfo.CurrentCulture,
                localizer.GetString("MsgConnected", "已连接: {0}{1}"),
                name,
                model);

            return new DeviceMonitorSnapshot(
                Status: DeviceProbeStatus.Connected,
                IsConnected: true,
                Udid: device.Udid,
                DeviceName: device.Name,
                ProductType: device.ProductType,
                StatusText: text);
        }

        string statusText = result.Status switch
        {
            DeviceProbeStatus.TrustRequired => localizer.GetString("MsgTrustRequired", "请解锁 iPhone 并点击“信任此电脑”"),
            DeviceProbeStatus.DriverServiceUnavailable => localizer.GetString("MsgDriverUnavailable", "Apple 驱动服务未运行 (请开启 iTunes)"),
            _ => localizer.GetString("DeviceDisconnected", "未检测到 iPhone (USB/AFC)")
        };

        return new DeviceMonitorSnapshot(
            Status: result.Status,
            IsConnected: false,
            Udid: null,
            DeviceName: null,
            ProductType: null,
            StatusText: statusText);
    }
}
