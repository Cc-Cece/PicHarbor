namespace PicHarbor.AppServices.Search;

/// <summary>
/// Platform seam for fast image/video dimension inspection and Live Photo companion lookup.
/// </summary>
public interface IMediaMetadataProbe
{
    /// <summary>Returns display pixel dimensions for the media file, or <see langword="null"/> if unavailable.</summary>
    (int Width, int Height)? GetDimensions(string fullPath);

    /// <summary>Finds a companion still image path for a Live Photo video, or <see langword="null"/>.</summary>
    string? FindLivePhotoStill(string videoPath);

    /// <summary>Finds a companion video path for a Live Photo still image, or <see langword="null"/>.</summary>
    string? FindLivePhotoVideo(string photoPath);
}
