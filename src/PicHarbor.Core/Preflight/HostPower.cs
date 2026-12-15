using PicHarbor.Core.Platform;

namespace PicHarbor.Core.Preflight;

/// <summary>Host AC/battery power state, used by the on-battery pre-flight warning (R14).</summary>
public enum HostPowerStatus
{
    /// <summary>Could not be determined.</summary>
    Unknown,

    /// <summary>Running on AC (mains) power.</summary>
    Ac,

    /// <summary>Running on battery.</summary>
    Battery,
}

/// <summary>Reads the host's power-line status via <see cref="PlatformServices.HostPower"/>.</summary>
internal static class HostPower
{
    /// <summary>Returns the current power state, or <see cref="HostPowerStatus.Unknown"/> if unavailable.</summary>
    public static HostPowerStatus Get() => PlatformServices.HostPower.GetStatus();
}
