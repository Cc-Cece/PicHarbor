using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Gui.Config;

namespace PicHarbor.Gui.Services;

internal sealed class WpfGooglePhotosConfigStore : IGooglePhotosConfigStore
{
    public static WpfGooglePhotosConfigStore Instance { get; } = new();

    public GooglePhotosConfigSnapshot Load()
    {
        AppConfig config = AppSettings.Load();
        return new GooglePhotosConfigSnapshot
        {
            AuthMethod = (GooglePhotosAuthMethod)config.GooglePhotosAuthMethod,
            OAuthCookie = config.GooglePhotosOAuthCookie,
            AccountEmail = config.GooglePhotosAccountEmail,
            AuthData = config.GooglePhotosAuthData,
            Proxy = config.GooglePhotosProxy,
            AlbumMode = Enum.IsDefined(typeof(GooglePhotosAlbumMode), config.GooglePhotosAlbumMode)
                ? (GooglePhotosAlbumMode)config.GooglePhotosAlbumMode
                : GooglePhotosAlbumMode.None,
            CustomAlbumName = config.GooglePhotosCustomAlbumName,
            AlbumId = config.GooglePhotosAlbumId,
            Threads = config.GooglePhotosThreads > 0 ? config.GooglePhotosThreads : 3,
            UnlimitedQuality = config.GooglePhotosUnlimitedQuality,
            StorageSaver = config.GooglePhotosStorageSaver,
            LiveStrategy = GooglePhotosScopeService.ParseLiveStrategy(config.GooglePhotosLiveStrategy),
            SkipExistingFilenames = config.GooglePhotosSkipExistingFilenames,
            GpmcPath = config.GooglePhotosGpmcPath,
            TimeoutSeconds = config.GooglePhotosTimeoutSeconds > 0 ? config.GooglePhotosTimeoutSeconds : 60,
            AutoRetryAttempts = config.GooglePhotosAutoRetryAttempts > 0 ? config.GooglePhotosAutoRetryAttempts : 3,
            RetryDelaySeconds = config.GooglePhotosRetryDelaySeconds > 0 ? config.GooglePhotosRetryDelaySeconds : 2.0,
        };
    }

    public void Save(GooglePhotosConfigSnapshot snapshot)
    {
        AppConfig config = AppSettings.Load();
        config.GooglePhotosAuthMethod = (int)snapshot.AuthMethod;
        config.GooglePhotosOAuthCookie = snapshot.OAuthCookie;
        config.GooglePhotosAccountEmail = snapshot.AccountEmail;
        config.GooglePhotosAuthData = snapshot.AuthData;
        config.GooglePhotosProxy = snapshot.Proxy;
        config.GooglePhotosAlbumMode = (int)snapshot.AlbumMode;
        config.GooglePhotosCustomAlbumName = snapshot.CustomAlbumName;
        config.GooglePhotosAlbumId = snapshot.AlbumId;
        config.GooglePhotosThreads = snapshot.Threads;
        config.GooglePhotosUnlimitedQuality = snapshot.UnlimitedQuality;
        config.GooglePhotosStorageSaver = snapshot.StorageSaver;
        config.GooglePhotosLiveStrategy = GooglePhotosScopeService.FormatLiveStrategy(snapshot.LiveStrategy);
        config.GooglePhotosSkipExistingFilenames = snapshot.SkipExistingFilenames;
        config.GooglePhotosGpmcPath = snapshot.GpmcPath;
        config.GooglePhotosTimeoutSeconds = snapshot.TimeoutSeconds;
        config.GooglePhotosAutoRetryAttempts = snapshot.AutoRetryAttempts;
        config.GooglePhotosRetryDelaySeconds = snapshot.RetryDelaySeconds;
        AppSettings.Save(config);
    }

    public void ClearCredentials()
    {
        AppConfig config = AppSettings.Load();
        config.GooglePhotosOAuthCookie = string.Empty;
        config.GooglePhotosAuthData = string.Empty;
        config.GooglePhotosAccountEmail = string.Empty;
        AppSettings.Save(config);
    }
}
