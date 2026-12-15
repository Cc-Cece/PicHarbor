using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;

namespace PicHarbor.Gui.ViewModels;

/// <summary>WPF item model for one photo/video inside a detected near-duplicate group.</summary>
public partial class NearDuplicateItemVm : ObservableObject
{
    public NearDuplicateItemVm(NearDuplicateItem item, string groupId)
    {
        Model = item;
        GroupId = groupId;
        isSelectedToKeep = item.IsRecommendedKeep;
        FileName = Path.GetFileName(item.RelativePath);
        FormatLabel = item.HasLiveMotionClip ? $"{item.Format} · Live" : item.Format;
        SizeText = ByteSize.Humanize(item.TotalSizeBytes);
        ResolutionText = item.Width is > 0 && item.Height is > 0 ? $"{item.Width}×{item.Height}" : "—";
        DeviceName = string.IsNullOrWhiteSpace(item.DeviceName) ? "—" : item.DeviceName;
        TakenAtText = item.TakenAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
        Thumbnail = TryLoadThumbnail(ArchivePathResolver.Resolve(item.Root, item.RelativePath), item.IsVideo);
    }

    public NearDuplicateItem Model { get; }
    public string GroupId { get; }
    public string FileName { get; }
    public string FormatLabel { get; }
    public string SizeText { get; }
    public string ResolutionText { get; }
    public string DeviceName { get; }
    public string TakenAtText { get; }
    public bool IsRecommendedKeep => Model.IsRecommendedKeep;
    public ImageSource? Thumbnail { get; }

    [ObservableProperty]
    private bool isSelectedToKeep;

    private static ImageSource? TryLoadThumbnail(string fullPath, bool isVideo)
    {
        if (isVideo || !File.Exists(fullPath)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 180;
            bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>WPF group model for a near-duplicate cluster.</summary>
public sealed class NearDuplicateGroupVm
{
    public NearDuplicateGroupVm(NearDuplicateGroup group)
    {
        GroupId = group.GroupId;
        IsVideoGroup = group.IsVideoGroup;
        Items = new ObservableCollection<NearDuplicateItemVm>(
            group.Items.Select(it => new NearDuplicateItemVm(it, group.GroupId)));
        HeaderText = $"{App.GetString("NearDupGroupLabel", "疑似重复组 #{0}").Replace("{0}", group.GroupId)} ({group.Items.Count})";
    }

    public string GroupId { get; }
    public bool IsVideoGroup { get; }
    public string HeaderText { get; }
    public ObservableCollection<NearDuplicateItemVm> Items { get; }
}

/// <summary>
/// WPF WIC-accelerated decoder for near-duplicate dHash computation: decodes still images in-process via WIC
/// and falls back to <see cref="FfmpegNearDuplicateDecoder"/> for videos or unsupported codecs.
/// </summary>
internal sealed class WicNearDuplicateDecoder : INearDuplicateMediaDecoder
{
    private readonly FfmpegNearDuplicateDecoder fallback = new();
    private readonly string? thumbnailCacheFolder;

    public WicNearDuplicateDecoder(string? thumbnailCacheFolder = null)
    {
        this.thumbnailCacheFolder = thumbnailCacheFolder;
    }

    public bool TryDecodeLuma9x8(string filePath, bool isVideo, out byte[] luma72)
    {
        luma72 = [];
        if (isVideo)
        {
            // Videos: extract keyframe via ffmpeg only for candidate pairs.
            return fallback.TryDecodeLuma9x8(filePath, isVideo: true, out luma72);
        }

        // Fast path: decode existing small JPEG thumbnail cache in-process via WIC.
        string? cachedThumb = ThumbnailCacheLocator.TryFindCachedThumbnail(filePath, thumbnailCacheFolder);
        if (cachedThumb is not null && TryDecodeImageWithWic(cachedThumb, out luma72))
        {
            return true;
        }

        // Fallback 1: in-process WIC on original image.
        if (TryDecodeImageWithWic(filePath, out luma72))
        {
            return true;
        }

        // Fallback 2: ffmpeg on original image.
        return fallback.TryDecodeLuma9x8(filePath, isVideo: false, out luma72);
    }

    public double? TryGetVideoDurationSeconds(string filePath)
        => fallback.TryGetVideoDurationSeconds(filePath);

    private static bool TryDecodeImageWithWic(string filePath, out byte[] luma72)
    {
        luma72 = [];
        if (!File.Exists(filePath)) return false;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return false;
            BitmapFrame frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0) return false;

            double scaleX = 9.0 / frame.PixelWidth;
            double scaleY = 8.0 / frame.PixelHeight;
            var scaled = new TransformedBitmap(frame, new ScaleTransform(scaleX, scaleY));
            var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
            int w = Math.Min(9, gray.PixelWidth);
            int h = Math.Min(8, gray.PixelHeight);
            if (w < 9 || h < 8) return false;

            byte[] buffer = new byte[9 * 8];
            gray.CopyPixels(new System.Windows.Int32Rect(0, 0, 9, 8), buffer, 9, 0);
            luma72 = buffer;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
