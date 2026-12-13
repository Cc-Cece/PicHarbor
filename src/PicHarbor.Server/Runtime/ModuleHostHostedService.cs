using PicHarbor.AppServices.Modules;

namespace PicHarbor.Server.Runtime;

/// <summary>
/// Hosted lifecycle bridge that starts persisted-enabled modules on server boot
/// and gracefully stops all running module processes on server shutdown.
/// </summary>
public sealed class ModuleHostHostedService(ModuleManager moduleManager) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await moduleManager.StartEnabledModulesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Module failures must never prevent PicHarbor Server startup.
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await moduleManager.StopAllAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort graceful shutdown.
        }
    }
}
