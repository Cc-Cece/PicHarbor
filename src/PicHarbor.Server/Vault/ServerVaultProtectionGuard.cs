using PicHarbor.AppServices.Abstractions;

namespace PicHarbor.Server.Vault;

internal sealed class ServerVaultProtectionGuard(IVaultBridge vaultBridge) : IArchiveProtectionGuard
{
    public async Task<bool> EnsureArchiveProtectionAsync(string archivePath, CancellationToken cancellationToken = default)
    {
        bool locked = await vaultBridge.IsPathLockedAsync(archivePath, cancellationToken);
        return !locked;
    }
}
