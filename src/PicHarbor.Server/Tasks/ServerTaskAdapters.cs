using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Core.Device;

namespace PicHarbor.Server.Tasks;

internal sealed class ServerPassthroughLocalizer : IStringLocalizer
{
    public string GetString(string key, string fallback) => fallback;
}

internal sealed class ServerNoOpProtectionGuard : IArchiveProtectionGuard
{
    public Task<bool> EnsureArchiveProtectionAsync(string archivePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}

internal sealed class ServerNoOpUpdateWorkGate : IUpdateWorkGate
{
    public bool IsInstalling => false;
}

internal sealed class ServerDefaultDeletedPhotoPolicy : IDeletedPhotoDecisionPolicy
{
    public bool? DecideDeletedPhoto(RemoteFile file) => false;
}

internal sealed class ServerInMemoryAndroidConfigStore : IAndroidBackupConfigStore
{
    private AndroidBackupConfigSnapshot snapshot = new();

    public AndroidBackupConfigSnapshot Load() => snapshot;

    public void Save(AndroidBackupConfigSnapshot value) => snapshot = value;

    public BackupVerificationSettings LoadVerificationSettings() =>
        new(StrictBackupVerification: false, FastBackupVerification: true, RebackupDeletedPhotos: false);
}
