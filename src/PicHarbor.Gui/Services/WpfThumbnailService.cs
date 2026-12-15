using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PicHarbor.AppServices.Search;
using PicHarbor.Gui.Util;

namespace PicHarbor.Gui.Services;

internal sealed class WpfThumbnailService : IThumbnailService
{
    public static WpfThumbnailService Instance { get; } = new();

    private static readonly string[] LiveStillExtensions =
    [
        ".heic", ".heif", ".jpg", ".jpeg", ".png", ".webp"
    ];

    public async Task<object?> LoadThumbnailAsync(string fullPath, bool isVideo, int decodeWidth, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return null;
        }

        ImageSource? thumb = isVideo ? LoadVideoStill(fullPath, decodeWidth) : LoadStillThumbnail(fullPath, decodeWidth);
        if (thumb is null && isVideo && !ct.IsCancellationRequested)
        {
            thumb = await ShellServices.GetVideoFrameAsync(fullPath, decodeWidth).ConfigureAwait(false);
        }

        return thumb;
    }

    public async Task<object?> LoadVideoPosterAsync(string fullPath, int decodeWidth, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return null;
        }

        ImageSource? poster = await Task.Run(() => LoadVideoStill(fullPath, decodeWidth), ct).ConfigureAwait(false);
        if (poster is null && !ct.IsCancellationRequested)
        {
            poster = await ShellServices.GetVideoFrameAsync(fullPath, decodeWidth).ConfigureAwait(false);
        }

        return poster;
    }

    public static bool IsVideoPath(string path)
    {
        string extension = Path.GetExtension(path);
        return extension is ".mp4" or ".mov" or ".m4v" or ".avi" or ".mkv" or ".wmv" or ".3gp";
    }

    private static ImageSource? LoadStillThumbnail(string fullPath, int decodeWidth)
    {
        ImageSource? frozen = LoadFrozenThumbnail(fullPath, decodeWidth);
        if (frozen is not null)
        {
            return frozen;
        }

        return IsHeif(fullPath)
            ? ShellServices.DecodeHeifStill(fullPath, decodeWidth) ?? ShellServices.GetShellThumbnail(fullPath, decodeWidth, decodeWidth, thumbnailOnly: false)
            : ShellServices.GetShellThumbnail(fullPath, decodeWidth, decodeWidth, thumbnailOnly: true);
    }

    private static ImageSource? LoadVideoStill(string videoPath, int decodeWidth)
    {
        string? still = FindLivePhotoStill(videoPath);
        if (still is not null)
        {
            ImageSource? fromStill = IsHeif(still)
                ? ShellServices.DecodeHeifStill(still, decodeWidth) ?? ShellServices.GetShellThumbnail(still, decodeWidth, decodeWidth, thumbnailOnly: false)
                : LoadFrozenThumbnail(still, decodeWidth) ?? ShellServices.GetShellThumbnail(still, decodeWidth, decodeWidth, thumbnailOnly: true);
            if (fromStill is not null)
            {
                return fromStill;
            }
        }

        return ShellServices.GetShellThumbnail(videoPath, decodeWidth, decodeWidth, thumbnailOnly: false);
    }

    private static string? FindLivePhotoStill(string videoPath)
    {
        string? directory = Path.GetDirectoryName(videoPath);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        string stem = Path.GetFileNameWithoutExtension(videoPath);
        if (string.IsNullOrEmpty(stem))
        {
            return null;
        }

        foreach (string extension in LiveStillExtensions)
        {
            string candidate = Path.Combine(directory, stem + extension);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsHeif(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".heic", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase);
    }

    private static ImageSource? LoadFrozenThumbnail(string filePath, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
