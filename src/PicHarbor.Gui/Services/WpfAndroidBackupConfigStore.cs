using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Gui.Config;

namespace PicHarbor.Gui.Services;

internal sealed class WpfAndroidBackupConfigStore : IAndroidBackupConfigStore
{
    public static WpfAndroidBackupConfigStore Instance { get; } = new();

    public AndroidBackupConfigSnapshot Load()
    {
        AppConfig config = AppSettings.Load();
        return new AndroidBackupConfigSnapshot
        {
            DestinationPath = config.DestinationPath,
            SelectedScheme = config.SelectedScheme,
            FtpHost = config.AndroidBackupFtpHost,
            FtpPort = config.AndroidBackupFtpPort,
            FtpUser = config.AndroidBackupFtpUser,
            FtpPassword = config.AndroidBackupFtpPassword,
            DeviceName = config.AndroidBackupDeviceName,
            DeviceId = config.AndroidBackupDeviceId,
            DeviceIdConfirmed = config.AndroidBackupDeviceIdConfirmed,
            MinFileSizeKb = config.AndroidBackupMinFileSizeKb,
            IgnoreSmallImages = config.AndroidBackupIgnoreSmallImages,
            IncludePhotos = config.AndroidBackupIncludePhotos,
            IncludeVideos = config.AndroidBackupIncludeVideos,
        };
    }

    public void Save(AndroidBackupConfigSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        AppConfig config = AppSettings.Load();
        config.DestinationPath = snapshot.DestinationPath;
        config.SelectedScheme = snapshot.SelectedScheme;
        config.AndroidBackupFtpHost = snapshot.FtpHost;
        config.AndroidBackupFtpPort = snapshot.FtpPort;
        config.AndroidBackupFtpUser = snapshot.FtpUser;
        config.AndroidBackupFtpPassword = snapshot.FtpPassword;
        config.AndroidBackupDeviceName = snapshot.DeviceName;
        config.AndroidBackupDeviceId = snapshot.DeviceId;
        config.AndroidBackupDeviceIdConfirmed = snapshot.DeviceIdConfirmed;
        config.AndroidBackupMinFileSizeKb = snapshot.MinFileSizeKb;
        config.AndroidBackupIgnoreSmallImages = snapshot.IgnoreSmallImages;
        config.AndroidBackupIncludePhotos = snapshot.IncludePhotos;
        config.AndroidBackupIncludeVideos = snapshot.IncludeVideos;
        AppSettings.Save(config);
    }

    public BackupVerificationSettings LoadVerificationSettings()
    {
        AppConfig config = AppSettings.Load();
        return new BackupVerificationSettings(
            config.StrictBackupVerification,
            config.FastBackupVerification,
            config.RebackupDeletedPhotos);
    }
}
