using PicHarbor.Core.GooglePhotos;

namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// Testable instance abstraction over <see cref="GooglePhotosSyncEngine"/> network and upload operations.
/// </summary>
public interface IGooglePhotosEngine
{
    /// <summary>Tests proxy reachability against Google Photos.</summary>
    Task<GooglePhotosProxyTestResult> TestProxyAsync(string? proxy, CancellationToken cancellationToken = default);

    /// <summary>Verifies Google Photos credentials via gpmc.</summary>
    Task<GooglePhotosAuthTestResult> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default);

    /// <summary>Resolves and prepares the ordered upload plan for the given archive and config.</summary>
    GooglePhotosUploadPlan PrepareUpload(
        string? archivePath,
        GooglePhotosSyncConfig config,
        CancellationToken cancellationToken = default,
        IProgress<GooglePhotosPreparationProgress>? preparationProgress = null);

    /// <summary>Executes the gpmc upload pipeline for the prepared plan or explicit target list.</summary>
    Task<GooglePhotosSyncResult> SyncAsync(
        string archivePath,
        GooglePhotosSyncConfig config,
        IProgress<GooglePhotosProgressSnapshot>? progress,
        Action<string>? onLog,
        Action<GooglePhotosProgressEvent>? onItemProcessed,
        CancellationToken cancellationToken = default,
        GooglePhotosUploadPlan? preparedPlan = null);
}

/// <summary>
/// Production <see cref="IGooglePhotosEngine"/> delegating directly to <see cref="GooglePhotosSyncEngine"/>.
/// </summary>
public sealed class GooglePhotosEngineAdapter : IGooglePhotosEngine
{
    /// <inheritdoc />
    public Task<GooglePhotosProxyTestResult> TestProxyAsync(string? proxy, CancellationToken cancellationToken = default) =>
        GooglePhotosSyncEngine.TestProxyAsync(proxy, cancellationToken);

    /// <inheritdoc />
    public Task<GooglePhotosAuthTestResult> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default) =>
        GooglePhotosSyncEngine.TestAuthAsync(config, cancellationToken);

    /// <inheritdoc />
    public GooglePhotosUploadPlan PrepareUpload(
        string? archivePath,
        GooglePhotosSyncConfig config,
        CancellationToken cancellationToken = default,
        IProgress<GooglePhotosPreparationProgress>? preparationProgress = null) =>
        GooglePhotosSyncEngine.PrepareUpload(archivePath, config, cancellationToken: cancellationToken, preparationProgress: preparationProgress);

    /// <inheritdoc />
    public Task<GooglePhotosSyncResult> SyncAsync(
        string archivePath,
        GooglePhotosSyncConfig config,
        IProgress<GooglePhotosProgressSnapshot>? progress,
        Action<string>? onLog,
        Action<GooglePhotosProgressEvent>? onItemProcessed,
        CancellationToken cancellationToken = default,
        GooglePhotosUploadPlan? preparedPlan = null) =>
        GooglePhotosSyncEngine.SyncAsync(archivePath, config, progress, onLog, onItemProcessed, cancellationToken, preparedPlan: preparedPlan);
}
