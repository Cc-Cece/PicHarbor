using PicHarbor.Core.Storage;
using StbImageSharp;

namespace PicHarbor.Server.Media;

/// <summary>
/// Cross-platform in-process decoder for near-duplicate dHash on PicHarbor.Server:
/// decodes existing JPEG thumbnail cache via StbImageSharp first, falling back to ffmpeg for videos or missing/HEIC files.
/// </summary>
public sealed class StbNearDuplicateDecoder : INearDuplicateMediaDecoder
{
    private readonly FfmpegNearDuplicateDecoder fallback;
    private readonly string? thumbnailCacheFolder;

    public StbNearDuplicateDecoder(string? thumbnailCacheFolder = null, string? explicitFfmpegPath = null)
    {
        this.thumbnailCacheFolder = thumbnailCacheFolder;
        fallback = new FfmpegNearDuplicateDecoder(explicitFfmpegPath);
    }

    public bool TryDecodeLuma9x8(string filePath, bool isVideo, out byte[] luma72)
    {
        luma72 = [];
        if (isVideo)
        {
            return fallback.TryDecodeLuma9x8(filePath, isVideo: true, out luma72);
        }

        string? cachedThumb = ThumbnailCacheLocator.TryFindCachedThumbnail(filePath, thumbnailCacheFolder);
        if (cachedThumb is not null && TryDecodeWithStb(cachedThumb, out luma72))
        {
            return true;
        }

        string ext = Path.GetExtension(filePath);
        if ((ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
            && TryDecodeWithStb(filePath, out luma72))
        {
            return true;
        }

        return fallback.TryDecodeLuma9x8(filePath, isVideo: false, out luma72);
    }

    public double? TryGetVideoDurationSeconds(string filePath)
        => fallback.TryGetVideoDurationSeconds(filePath);

    private static bool TryDecodeWithStb(string path, out byte[] luma72)
    {
        luma72 = [];
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ImageResult img = ImageResult.FromStream(stream, ColorComponents.Grey);
            if (img.Width <= 0 || img.Height <= 0 || img.Data is null || img.Data.Length < img.Width * img.Height)
            {
                return false;
            }

            byte[] outLuma = new byte[9 * 8];
            double scaleX = (double)img.Width / 9.0;
            double scaleY = (double)img.Height / 8.0;
            for (int y = 0; y < 8; y++)
            {
                int y0 = Math.Clamp((int)Math.Floor(y * scaleY), 0, img.Height - 1);
                int y1 = Math.Clamp((int)Math.Ceiling((y + 1) * scaleY), y0 + 1, img.Height);
                for (int x = 0; x < 9; x++)
                {
                    int x0 = Math.Clamp((int)Math.Floor(x * scaleX), 0, img.Width - 1);
                    int x1 = Math.Clamp((int)Math.Ceiling((x + 1) * scaleX), x0 + 1, img.Width);
                    long sum = 0;
                    int count = 0;
                    for (int py = y0; py < y1; py++)
                    {
                        int rowOffset = py * img.Width;
                        for (int px = x0; px < x1; px++)
                        {
                            sum += img.Data[rowOffset + px];
                            count++;
                        }
                    }
                    outLuma[y * 9 + x] = count > 0 ? (byte)(sum / count) : (byte)0;
                }
            }

            luma72 = outLuma;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
