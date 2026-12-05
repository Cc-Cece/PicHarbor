using System.Security.Cryptography;
using System.Text;
using PicHarbor.AppServices.Search;

namespace PicHarbor.Server.Media;

public sealed record CachedThumbnail(
    string CacheFilePath,
    string ContentType,
    string ETag,
    DateTimeOffset LastModifiedUtc);

/// <summary>
/// Cross-platform server thumbnail service backed by an atomic on-disk cache.
/// Implements <see cref="IThumbnailService"/> from <c>PicHarbor.AppServices</c>.
/// </summary>
public sealed class ServerThumbnailService : IThumbnailService
{
    private readonly IImageThumbnailEncoder encoder;
    private readonly string cacheRoot;

    public ServerThumbnailService(IImageThumbnailEncoder encoder, string? cacheRoot = null)
    {
        this.encoder = encoder;
        this.cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
            ? Path.Combine(Path.GetTempPath(), "picharbor-thumbnails")
            : Path.GetFullPath(cacheRoot);
    }

    public Task<CachedThumbnail> GetOrCreateAsync(string sourcePath, int maxDimension, CancellationToken ct = default)
    {
        return Task.Run(() => GetOrCreateCore(sourcePath, maxDimension, ct), ct);
    }

    async Task<object?> IThumbnailService.LoadThumbnailAsync(string fullPath, bool isVideo, int decodeWidth, CancellationToken ct)
    {
        if (!File.Exists(fullPath))
        {
            return null;
        }

        try
        {
            return await GetOrCreateAsync(fullPath, decodeWidth, ct).ConfigureAwait(false);
        }
        catch (UnsupportedMediaException)
        {
            return null;
        }
    }

    async Task<object?> IThumbnailService.LoadVideoPosterAsync(string fullPath, int decodeWidth, CancellationToken ct)
    {
        if (!File.Exists(fullPath))
        {
            return null;
        }

        try
        {
            return await GetOrCreateAsync(fullPath, decodeWidth, ct).ConfigureAwait(false);
        }
        catch (UnsupportedMediaException)
        {
            return null;
        }
    }

    private CachedThumbnail GetOrCreateCore(string sourcePath, int maxDimension, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists)
        {
            throw new FileNotFoundException("Source media file not found.", sourcePath);
        }

        string ext = sourceInfo.Extension;
        if (!encoder.CanHandleExtension(ext))
        {
            throw new UnsupportedMediaException($"Media extension '{ext}' is not supported for thumbnail generation.");
        }

        DateTimeOffset lastModifiedUtc = TruncateToSeconds(sourceInfo.LastWriteTimeUtc);
        string cacheKey = ComputeCacheKey(sourceInfo.FullName, sourceInfo.LastWriteTimeUtc.Ticks, sourceInfo.Length, maxDimension);
        string subDir = Path.Combine(cacheRoot, cacheKey[..2]);
        string cacheFilePath = Path.Combine(subDir, cacheKey + encoder.OutputExtension);
        string etag = $"\"{cacheKey}\"";

        if (File.Exists(cacheFilePath))
        {
            return new CachedThumbnail(cacheFilePath, encoder.OutputContentType, etag, lastModifiedUtc);
        }

        Directory.CreateDirectory(subDir);
        string tempPath = Path.Combine(subDir, $"{cacheKey}.{Guid.NewGuid():N}.tmp");

        try
        {
            ct.ThrowIfCancellationRequested();
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Encode(sourceInfo.FullName, maxDimension, fs);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, cacheFilePath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        return new CachedThumbnail(cacheFilePath, encoder.OutputContentType, etag, lastModifiedUtc);
    }

    public const string CacheVersion = "v2";

    private static string ComputeCacheKey(string fullPath, long mtimeUtcTicks, long sizeBytes, int maxDimension)
    {
        string input = $"{CacheVersion}|{fullPath}|{mtimeUtcTicks}|{sizeBytes}|{maxDimension}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static DateTimeOffset TruncateToSeconds(DateTime utc)
    {
        long ticks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
