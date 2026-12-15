using System.Collections.Concurrent;
using MetadataExtractor;
using MetadataExtractor.Formats.Bmp;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Gif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.WebP;

namespace PicHarbor.Server.Media;

/// <summary>
/// Lightweight header-only media dimension cache (EXIF-orientation aware) so gallery responses
/// return true pixel aspect ratios up front, avoiding client-side post-load relayout flicker.
/// </summary>
public static class MediaDimensionCache
{
    private readonly record struct CacheEntry(long LastWriteTicks, int Width, int Height);

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool TryGetDimensions(string fullPath, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        long ticks;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return false;
            }

            ticks = info.LastWriteTimeUtc.Ticks;
        }
        catch
        {
            return false;
        }

        if (Cache.TryGetValue(fullPath, out CacheEntry cached) && cached.LastWriteTicks == ticks)
        {
            width = cached.Width;
            height = cached.Height;
            return width > 0 && height > 0;
        }

        (int w, int h) = ProbeHeaderDimensions(fullPath);
        Cache[fullPath] = new CacheEntry(ticks, w, h);
        width = w;
        height = h;
        return w > 0 && h > 0;
    }

    private static (int Width, int Height) ProbeHeaderDimensions(string fullPath)
    {
        try
        {
            IReadOnlyList<MetadataExtractor.Directory> dirs = ImageMetadataReader.ReadMetadata(fullPath);
            int w = 0;
            int h = 0;
            int orientation = 1;

            foreach (MetadataExtractor.Directory dir in dirs)
            {
                if (dir is ExifIfd0Directory ifd0 && ifd0.TryGetInt32(ExifDirectoryBase.TagOrientation, out int o))
                {
                    orientation = o;
                }

                if (w > 0 && h > 0)
                {
                    continue;
                }

                if (dir is JpegDirectory jpeg)
                {
                    w = jpeg.GetImageWidth();
                    h = jpeg.GetImageHeight();
                }
                else if (dir is PngDirectory png
                    && png.TryGetInt32(PngDirectory.TagImageWidth, out int pw)
                    && png.TryGetInt32(PngDirectory.TagImageHeight, out int ph))
                {
                    w = pw;
                    h = ph;
                }
                else if (dir is WebPDirectory webp
                    && webp.TryGetInt32(WebPDirectory.TagImageWidth, out int ww)
                    && webp.TryGetInt32(WebPDirectory.TagImageHeight, out int wh))
                {
                    w = ww;
                    h = wh;
                }
                else if (dir is GifHeaderDirectory gif
                    && gif.TryGetInt32(GifHeaderDirectory.TagImageWidth, out int gw)
                    && gif.TryGetInt32(GifHeaderDirectory.TagImageHeight, out int gh))
                {
                    w = gw;
                    h = gh;
                }
                else if (dir is BmpHeaderDirectory bmp
                    && bmp.TryGetInt32(BmpHeaderDirectory.TagImageWidth, out int bw)
                    && bmp.TryGetInt32(BmpHeaderDirectory.TagImageHeight, out int bh))
                {
                    w = bw;
                    h = Math.Abs(bh);
                }
                else if (dir is QuickTimeTrackHeaderDirectory qtTrack
                    && qtTrack.TryGetInt32(QuickTimeTrackHeaderDirectory.TagWidth, out int qw)
                    && qtTrack.TryGetInt32(QuickTimeTrackHeaderDirectory.TagHeight, out int qh)
                    && qw > 0 && qh > 0)
                {
                    w = qw;
                    h = qh;
                }
                else if (dir is ExifSubIfdDirectory subIfd
                    && subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out int ew)
                    && subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out int eh))
                {
                    w = ew;
                    h = eh;
                }
            }

            if (w <= 0 || h <= 0)
            {
                return (0, 0);
            }

            // Swap dimensions for 90°/270° EXIF orientations (5, 6, 7, 8).
            if (orientation is 5 or 6 or 7 or 8)
            {
                return (h, w);
            }

            return (w, h);
        }
        catch
        {
            return (0, 0);
        }
    }
}
