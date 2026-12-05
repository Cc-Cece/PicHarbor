using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Device;
using PicHarbor.Gui.Updates;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.Services;

internal sealed class WpfUpdateWorkGate : IUpdateWorkGate
{
    public static WpfUpdateWorkGate Instance { get; } = new();

    public bool IsInstalling => UpdateWorkGate.IsInstalling;
}

internal sealed class WpfArchiveProtectionGuard : IArchiveProtectionGuard
{
    public static WpfArchiveProtectionGuard Instance { get; } = new();

    public Task<bool> EnsureArchiveProtectionAsync(string archiveRoot, CancellationToken cancellationToken = default) =>
        BackupPreferences.EnsureArchiveProtectionAsync(archiveRoot);
}

internal sealed class WpfDeletedPhotoDecisionPolicy : IDeletedPhotoDecisionPolicy
{
    public static WpfDeletedPhotoDecisionPolicy Instance { get; } = new();

    public bool? DecideDeletedPhoto(RemoteFile file) =>
        BackupPreferences.DecideDeletedPhoto(file);
}
