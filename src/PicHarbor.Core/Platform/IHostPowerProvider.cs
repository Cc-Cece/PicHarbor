using PicHarbor.Core.Preflight;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Platform abstraction for querying whether the host computer is running on AC or battery power.
/// </summary>
public interface IHostPowerProvider
{
    /// <summary>
    /// Reads the host's current power-line status, or <see cref="HostPowerStatus.Unknown"/> if unavailable.
    /// </summary>
    /// <returns>The detected host power state.</returns>
    HostPowerStatus GetStatus();
}

/// <summary>
/// Non-Windows fallback that reports <see cref="HostPowerStatus.Unknown"/>.
/// </summary>
public sealed class UnknownHostPowerProvider : IHostPowerProvider
{
    /// <inheritdoc />
    public HostPowerStatus GetStatus() => HostPowerStatus.Unknown;
}
