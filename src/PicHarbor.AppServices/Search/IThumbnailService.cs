namespace PicHarbor.AppServices.Search;

/// <summary>
/// Platform seam for decoding list thumbnails and video posters.
/// Returns an opaque platform image object (e.g. WPF <c>ImageSource</c>).
/// </summary>
public interface IThumbnailService
{
    /// <summary>Decodes a thumbnail for a still image or video file.</summary>
    Task<object?> LoadThumbnailAsync(string fullPath, bool isVideo, int decodeWidth, CancellationToken ct);

    /// <summary>Decodes a higher-resolution poster frame for a video preview.</summary>
    Task<object?> LoadVideoPosterAsync(string fullPath, int decodeWidth, CancellationToken ct);
}
