using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PicHarbor.Core.Preflight;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows host power provider backed by <c>kernel32.dll</c> <c>GetSystemPowerStatus</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsHostPowerProvider : IHostPowerProvider
{
    /// <inheritdoc />
    public HostPowerStatus GetStatus()
    {
        try
        {
            if (GetSystemPowerStatus(out SystemPowerStatus status))
            {
                return status.AcLineStatus switch
                {
                    0 => HostPowerStatus.Battery,
                    1 => HostPowerStatus.Ac,
                    _ => HostPowerStatus.Unknown,
                };
            }
        }
        catch (Exception)
        {
            // Power status is advisory only; never fail a run because we couldn't read it.
        }

        return HostPowerStatus.Unknown;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }
}
