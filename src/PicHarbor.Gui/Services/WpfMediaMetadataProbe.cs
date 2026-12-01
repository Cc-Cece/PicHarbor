using PicHarbor.AppServices.Search;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.Services;

internal sealed class WpfMediaMetadataProbe : IMediaMetadataProbe
{
    public static WpfMediaMetadataProbe Instance { get; } = new();

    public (int Width, int Height)? GetDimensions(string fullPath) =>
        ImageDimensionHelper.GetDimensions(fullPath);

    public string? FindLivePhotoStill(string videoPath) =>
        ImageDimensionHelper.FindLivePhotoStill(videoPath);

    public string? FindLivePhotoVideo(string photoPath) =>
        ImageDimensionHelper.FindLivePhotoVideo(photoPath);
}
