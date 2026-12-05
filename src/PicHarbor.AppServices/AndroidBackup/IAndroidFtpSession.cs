using PicHarbor.Core.Android;
using PicHarbor.Core.Device;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Short-lived FTP control session abstraction for connection tests, identity checks, and album discovery.
/// </summary>
public interface IAndroidFtpSession : IDisposable
{
    /// <summary>Connects and authenticates to the Android FTP server.</summary>
    Task ConnectAsync(AndroidFtpEndpoint endpoint, CancellationToken cancellationToken = default);

    /// <summary>Reads and compares the device identity file stored under <paramref name="remoteRootDirectory"/>.</summary>
    Task<DeviceIdentityResult> ResolveIdentityAsync(
        string remoteRootDirectory,
        string currentDeviceId,
        CancellationToken cancellationToken = default);

    /// <summary>Discovers eligible albums on the connected Android FTP server.</summary>
    Task<IReadOnlyList<AndroidAlbumItem>> DiscoverAlbumsAsync(
        AndroidBackupFilterOptions filterOptions,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Media-source client abstraction for Android incremental backup runs.
/// </summary>
public interface IAndroidBackupClient : IMediaSourceClient
{
    /// <summary>Enumerates eligible media files across the selected remote album paths.</summary>
    Task<IReadOnlyList<RemoteFile>> EnumerateFilesAsync(
        IEnumerable<string> albumPaths,
        AndroidBackupFilterOptions filterOptions,
        DateTime? dateFrom = null,
        DateTime? dateTo = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends a control-channel keep-alive while paused.</summary>
    Task KeepAliveAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Factory creating Android FTP sessions and backup clients.
/// </summary>
public interface IAndroidFtpSessionFactory
{
    /// <summary>Creates a new short-lived FTP session.</summary>
    IAndroidFtpSession CreateSession();

    /// <summary>Creates a new FTP backup client for the given endpoint and device metadata.</summary>
    IAndroidBackupClient CreateBackupClient(AndroidFtpEndpoint endpoint, string deviceId, string deviceName);
}

/// <summary>
/// Production <see cref="IAndroidFtpSessionFactory"/> backed by <see cref="SimpleFtpClient"/> and <see cref="FtpAndroidBackupClient"/>.
/// </summary>
public sealed class FtpAndroidSessionFactory : IAndroidFtpSessionFactory
{
    /// <inheritdoc />
    public IAndroidFtpSession CreateSession() => new SimpleFtpSessionAdapter();

    /// <inheritdoc />
    public IAndroidBackupClient CreateBackupClient(AndroidFtpEndpoint endpoint, string deviceId, string deviceName)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new FtpBackupClientAdapter(new FtpAndroidBackupClient(
            endpoint.Host,
            endpoint.Port,
            endpoint.User,
            endpoint.Password,
            deviceId: deviceId,
            deviceName: deviceName));
    }

    private sealed class SimpleFtpSessionAdapter : IAndroidFtpSession
    {
        private readonly SimpleFtpClient client = new();

        public Task ConnectAsync(AndroidFtpEndpoint endpoint, CancellationToken cancellationToken = default) =>
            client.ConnectAsync(endpoint.Host, endpoint.Port, endpoint.User, endpoint.Password, cancellationToken);

        public Task<DeviceIdentityResult> ResolveIdentityAsync(
            string remoteRootDirectory,
            string currentDeviceId,
            CancellationToken cancellationToken = default) =>
            AndroidDeviceDetector.ResolveIdentityAsync(client, remoteRootDirectory, currentDeviceId, cancellationToken);

        public Task<IReadOnlyList<AndroidAlbumItem>> DiscoverAlbumsAsync(
            AndroidBackupFilterOptions filterOptions,
            CancellationToken cancellationToken = default) =>
            AndroidAlbumDiscovery.DiscoverAlbumsAsync(client, filterOptions, cancellationToken);

        public void Dispose() => client.Dispose();
    }

    private sealed class FtpBackupClientAdapter(FtpAndroidBackupClient inner) : IAndroidBackupClient
    {
        public DeviceInfo? Device => inner.Device;

        public Task ConnectAsync(CancellationToken cancellationToken = default) =>
            inner.ConnectAsync(cancellationToken);

        public Task<IReadOnlyList<string>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
            inner.ListDirectoryAsync(path, cancellationToken);

        public Task<RemoteFileInfo> GetFileInfoAsync(string path, CancellationToken cancellationToken = default) =>
            inner.GetFileInfoAsync(path, cancellationToken);

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
            inner.OpenReadAsync(path, cancellationToken);

        public Task<IReadOnlyList<RemoteFile>> EnumerateFilesAsync(
            IEnumerable<string> albumPaths,
            AndroidBackupFilterOptions filterOptions,
            DateTime? dateFrom = null,
            DateTime? dateTo = null,
            CancellationToken cancellationToken = default) =>
            inner.EnumerateFilesAsync(albumPaths, filterOptions, dateFrom, dateTo, cancellationToken);

        public Task KeepAliveAsync(CancellationToken cancellationToken = default) =>
            inner.UnderlyingFtpClient.KeepAliveAsync(cancellationToken);

        public void Dispose() => inner.Dispose();
    }
}
