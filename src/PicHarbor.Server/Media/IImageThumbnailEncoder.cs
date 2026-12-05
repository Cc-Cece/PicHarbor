using System.Diagnostics;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using StbImageSharp;
using StbImageWriteSharp;
using ReadColorComponents = StbImageSharp.ColorComponents;
using WriteColorComponents = StbImageWriteSharp.ColorComponents;

namespace PicHarbor.Server.Media;

public sealed class UnsupportedMediaException(string message, Exception? inner = null, string? errorCode = null)
    : Exception(message, inner)
{
    public string? ErrorCode { get; } = errorCode;
}

/// <summary>
/// Cross-platform seam for decoding HEIC/HEIF containers into a standard image stream
/// consumable by <see cref="StbThumbnailEncoder"/>.
/// </summary>
public interface IHeicDecoder
{
    Stream DecodeToImageStream(string heicPath);
}

/// <summary>
/// Default <see cref="IHeicDecoder"/> that delegates to <c>heif-convert</c> (from libheif) when present on PATH.
/// Throws <see cref="UnsupportedMediaException"/> when unavailable rather than returning broken output.
/// </summary>
public sealed class CliHeicDecoder : IHeicDecoder
{
    public Stream DecodeToImageStream(string heicPath)
    {
        string tempPng = Path.Combine(Path.GetTempPath(), $"picharbor-heic-{Guid.NewGuid():N}.png");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "heif-convert",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(heicPath);
            psi.ArgumentList.Add(tempPng);

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                throw new UnsupportedMediaException("HEIC decoding requires 'heif-convert' (libheif) on PATH.", errorCode: "DECODER_MISSING_LIBHEIF");
            }

            if (!proc.WaitForExit(30_000) || proc.ExitCode != 0 || !File.Exists(tempPng))
            {
                throw new UnsupportedMediaException("HEIC decoding failed via 'heif-convert'.");
            }

            return new MemoryStream(File.ReadAllBytes(tempPng), writable: false);
        }
        catch (UnsupportedMediaException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new UnsupportedMediaException("HEIC decoding is unavailable on this host (install libheif / heif-convert).", ex, errorCode: "DECODER_MISSING_LIBHEIF");
        }
        finally
        {
            try
            {
                if (File.Exists(tempPng))
                {
                    File.Delete(tempPng);
                }
            }
            catch
            {
            }
        }
    }
}

/// <summary>
/// Cross-platform seam for decoding source images (JPEG/PNG/HEIC/HEIF) and encoding thumbnails.
/// </summary>
public interface IImageThumbnailEncoder
{
    string OutputContentType { get; }

    string OutputExtension { get; }

    bool CanHandleExtension(string extension);

    void Encode(string sourcePath, int maxDimension, Stream output);
}

public sealed class StbThumbnailEncoder(IHeicDecoder heicDecoder, IVideoMediaProcessor? videoProcessor = null) : IImageThumbnailEncoder
{
    private static readonly HashSet<string> DirectExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp"
    };

    private static readonly HashSet<string> HeicExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif"
    };

    private static readonly HashSet<string> WebpExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".webp"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4", ".m4v", ".mkv", ".webm", ".avi", ".3gp"
    };

    public string OutputContentType => "image/jpeg";

    public string OutputExtension => ".jpg";

    public bool CanHandleExtension(string extension) =>
        DirectExtensions.Contains(extension)
        || HeicExtensions.Contains(extension)
        || (videoProcessor is not null && (VideoExtensions.Contains(extension) || WebpExtensions.Contains(extension)));

    public void Encode(string sourcePath, int maxDimension, Stream output)
    {
        string ext = Path.GetExtension(sourcePath);
        if (!CanHandleExtension(ext))
        {
            throw new UnsupportedMediaException($"Media extension '{ext}' is not supported for thumbnail generation.");
        }

        byte[] pixels;
        int width;
        int height;
        bool orientationApplied = false;

        if (HeicExtensions.Contains(ext))
        {
            (pixels, width, height, orientationApplied) = DecodeHeic(sourcePath);
        }
        else if (VideoExtensions.Contains(ext) || WebpExtensions.Contains(ext))
        {
            (pixels, width, height) = DecodeVideoPoster(sourcePath);
            orientationApplied = true;
        }
        else
        {
            try
            {
                using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                ImageResult decoded = ImageResult.FromStream(fs, ReadColorComponents.RedGreenBlueAlpha);
                (pixels, width, height) = (decoded.Data, decoded.Width, decoded.Height);
            }
            catch (Exception ex)
            {
                throw new UnsupportedMediaException($"Unable to decode image '{Path.GetFileName(sourcePath)}'.", ex);
            }
        }

        if (!orientationApplied)
        {
            int orientation = ReadExifOrientation(sourcePath);
            (pixels, width, height) = ApplyOrientation(pixels, width, height, orientation);
        }

        (byte[] resized, int targetW, int targetH) = ResizeToMax(pixels, width, height, maxDimension);

        var writer = new ImageWriter();
        writer.WriteJpg(resized, targetW, targetH, WriteColorComponents.RedGreenBlueAlpha, output, quality: 85);
    }

    private (byte[] Pixels, int Width, int Height, bool OrientationApplied) DecodeHeic(string sourcePath)
    {
        if (heicDecoder is IRgbaHeicDecoder rgbaDecoder)
        {
            try
            {
                DecodedRgbaImage rgba = rgbaDecoder.DecodeToRgba(sourcePath);
                return (rgba.Pixels, rgba.Width, rgba.Height, rgba.OrientationApplied);
            }
            catch (NativeHeifUnavailableException)
            {
                // Fall through to CLI fallback when native libheif is not installed.
            }
        }

        try
        {
            using Stream sourceStream = heicDecoder is LibHeifNativeDecoder nativeDecoder
                ? nativeDecoder.DecodeViaCliFallback(sourcePath)
                : heicDecoder.DecodeToImageStream(sourcePath);

            ImageResult decoded = ImageResult.FromStream(sourceStream, ReadColorComponents.RedGreenBlueAlpha);
            return (decoded.Data, decoded.Width, decoded.Height, false);
        }
        catch (UnsupportedMediaException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new UnsupportedMediaException($"Unable to decode HEIC image '{Path.GetFileName(sourcePath)}'.", ex);
        }
    }

    private (byte[] Pixels, int Width, int Height) DecodeVideoPoster(string sourcePath)
    {
        if (videoProcessor is null || !videoProcessor.IsAvailable)
        {
            throw new UnsupportedMediaException("Video poster extraction requires ffmpeg.", errorCode: "DECODER_MISSING_FFMPEG");
        }

        using var posterStream = new MemoryStream();
        if (!videoProcessor.TryExtractPosterFrame(sourcePath, posterStream) || posterStream.Length == 0)
        {
            throw new UnsupportedMediaException($"Unable to extract video poster frame for '{Path.GetFileName(sourcePath)}'.");
        }

        posterStream.Position = 0;
        try
        {
            ImageResult decoded = ImageResult.FromStream(posterStream, ReadColorComponents.RedGreenBlueAlpha);
            return (decoded.Data, decoded.Width, decoded.Height);
        }
        catch (Exception ex)
        {
            throw new UnsupportedMediaException($"Unable to decode video poster frame for '{Path.GetFileName(sourcePath)}'.", ex);
        }
    }

    private static int ReadExifOrientation(string sourcePath)
    {
        try
        {
            IReadOnlyList<MetadataExtractor.Directory> dirs = ImageMetadataReader.ReadMetadata(sourcePath);
            ExifIfd0Directory? ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
            if (ifd0 is not null && ifd0.TryGetInt32(ExifDirectoryBase.TagOrientation, out int orientation))
            {
                return orientation;
            }
        }
        catch
        {
        }

        return 1;
    }

    public static (byte[] Pixels, int Width, int Height) ResizeToMax(byte[] src, int srcW, int srcH, int maxDimension)
    {
        if (srcW <= maxDimension && srcH <= maxDimension)
        {
            return (src, srcW, srcH);
        }

        double scale = Math.Min((double)maxDimension / srcW, (double)maxDimension / srcH);
        int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
        int dstH = Math.Max(1, (int)Math.Round(srcH * scale));

        // Multi-step 2x box halving for large downscale ratios before the final exact area-average pass.
        byte[] cur = src;
        int curW = srcW;
        int curH = srcH;
        while (curW >= dstW * 2 && curH >= dstH * 2)
        {
            int nextW = Math.Max(dstW, curW / 2);
            int nextH = Math.Max(dstH, curH / 2);
            cur = DownscaleAreaAverage(cur, curW, curH, nextW, nextH);
            curW = nextW;
            curH = nextH;
        }

        if (curW == dstW && curH == dstH)
        {
            return (cur, curW, curH);
        }

        return (DownscaleAreaAverage(cur, curW, curH, dstW, dstH), dstW, dstH);
    }

    internal static byte[] DownscaleAreaAverage(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        byte[] dst = new byte[dstW * dstH * 4];
        double xRatio = (double)srcW / dstW;
        double yRatio = (double)srcH / dstH;

        for (int y = 0; y < dstH; y++)
        {
            double sy0 = y * yRatio;
            double sy1 = (y + 1) * yRatio;
            int iy0 = Math.Clamp((int)Math.Floor(sy0), 0, srcH - 1);
            int iy1 = Math.Clamp((int)Math.Ceiling(sy1) - 1, iy0, srcH - 1);

            for (int x = 0; x < dstW; x++)
            {
                double sx0 = x * xRatio;
                double sx1 = (x + 1) * xRatio;
                int ix0 = Math.Clamp((int)Math.Floor(sx0), 0, srcW - 1);
                int ix1 = Math.Clamp((int)Math.Ceiling(sx1) - 1, ix0, srcW - 1);

                double r = 0, g = 0, b = 0, a = 0, weightSum = 0;

                for (int sy = iy0; sy <= iy1; sy++)
                {
                    double wy = Math.Min(sy + 1.0, sy1) - Math.Max(sy, sy0);
                    if (wy <= 0)
                    {
                        continue;
                    }

                    int rowOffset = sy * srcW;
                    for (int sx = ix0; sx <= ix1; sx++)
                    {
                        double wx = Math.Min(sx + 1.0, sx1) - Math.Max(sx, sx0);
                        if (wx <= 0)
                        {
                            continue;
                        }

                        double w = wx * wy;
                        int idx = (rowOffset + sx) * 4;
                        r += src[idx] * w;
                        g += src[idx + 1] * w;
                        b += src[idx + 2] * w;
                        a += src[idx + 3] * w;
                        weightSum += w;
                    }
                }

                int dstIdx = (y * dstW + x) * 4;
                if (weightSum > 0)
                {
                    double inv = 1.0 / weightSum;
                    dst[dstIdx] = (byte)Math.Clamp((int)Math.Round(r * inv), 0, 255);
                    dst[dstIdx + 1] = (byte)Math.Clamp((int)Math.Round(g * inv), 0, 255);
                    dst[dstIdx + 2] = (byte)Math.Clamp((int)Math.Round(b * inv), 0, 255);
                    dst[dstIdx + 3] = (byte)Math.Clamp((int)Math.Round(a * inv), 0, 255);
                }
            }
        }

        return dst;
    }

    private static (byte[] Pixels, int Width, int Height) ApplyOrientation(byte[] src, int w, int h, int orientation)
    {
        if (orientation is <= 1 or > 8)
        {
            return (src, w, h);
        }

        bool swap = orientation is 5 or 6 or 7 or 8;
        int dstW = swap ? h : w;
        int dstH = swap ? w : h;
        byte[] dst = new byte[dstW * dstH * 4];

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                (int dx, int dy) = orientation switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (h - 1 - y, x),
                    7 => (h - 1 - y, w - 1 - x),
                    8 => (y, w - 1 - x),
                    _ => (x, y)
                };

                int sIdx = (y * w + x) * 4;
                int dIdx = (dy * dstW + dx) * 4;
                Buffer.BlockCopy(src, sIdx, dst, dIdx, 4);
            }
        }

        return (dst, dstW, dstH);
    }
}
