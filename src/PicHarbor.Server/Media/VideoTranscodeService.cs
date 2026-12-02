using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PicHarbor.Server.Media;

public enum DetectedVideoCodec
{
    Unknown = 0,
    H264 = 1,
    Hevc = 2
}

public sealed record CachedVideo(
    string FilePath,
    string ContentType,
    bool IsTranscoded);

/// <summary>
/// Cross-platform seam for video poster extraction and HEVC-to-H.264 compatibility transcoding.
/// </summary>
public interface IVideoMediaProcessor
{
    bool IsAvailable { get; }

    DetectedVideoCodec ProbeVideoCodec(string videoPath);

    bool TryExtractPosterFrame(string videoPath, Stream outputJpegStream);

    Task<bool> TranscodeToH264Async(string inputPath, string outputMp4Path, CancellationToken ct);
}

/// <summary>
/// Fast pure-C# ISO BMFF (MP4/MOV) box scanner that inspects <c>stsd</c> sample entries
/// to distinguish H.264 (<c>avc1</c>/<c>avc3</c>) from HEVC (<c>hvc1</c>/<c>hev1</c>) without spawning a subprocess.
/// </summary>
public static class Mp4CodecProbe
{
    private static readonly HashSet<string> ContainerBoxes = new(StringComparer.Ordinal)
    {
        "moov", "trak", "mdia", "minf", "stbl", "edts", "dinf"
    };

    public static DetectedVideoCodec Probe(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ScanBoxes(fs, 0, fs.Length, depth: 0);
        }
        catch
        {
            return DetectedVideoCodec.Unknown;
        }
    }

    private static DetectedVideoCodec ScanBoxes(FileStream fs, long start, long end, int depth)
    {
        if (depth > 8 || start >= end)
        {
            return DetectedVideoCodec.Unknown;
        }

        Span<byte> header = stackalloc byte[8];
        Span<byte> extSize = stackalloc byte[8];
        long pos = start;

        while (pos + 8 <= end)
        {
            fs.Position = pos;
            if (fs.Read(header) < 8)
            {
                break;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            string type = Encoding.ASCII.GetString(header[4..8]);
            long payloadStart = pos + 8;

            if (size == 1)
            {
                if (pos + 16 > end || fs.Read(extSize) < 8)
                {
                    break;
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(extSize);
                payloadStart = pos + 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }

            if (size < payloadStart - pos || pos + size > end)
            {
                break;
            }

            long boxEnd = pos + size;

            if (type == "stsd")
            {
                DetectedVideoCodec found = InspectStsd(fs, payloadStart, boxEnd);
                if (found != DetectedVideoCodec.Unknown)
                {
                    return found;
                }
            }
            else if (ContainerBoxes.Contains(type))
            {
                DetectedVideoCodec found = ScanBoxes(fs, payloadStart, boxEnd, depth + 1);
                if (found != DetectedVideoCodec.Unknown)
                {
                    return found;
                }
            }

            pos = boxEnd;
        }

        return DetectedVideoCodec.Unknown;
    }

    private static DetectedVideoCodec InspectStsd(FileStream fs, long payloadStart, long boxEnd)
    {
        // stsd fullbox: 4 bytes version/flags + 4 bytes entry_count, then sample entries (4 bytes size + 4 bytes 4CC)
        if (payloadStart + 16 > boxEnd)
        {
            return DetectedVideoCodec.Unknown;
        }

        fs.Position = payloadStart + 4;
        Span<byte> buf = stackalloc byte[8];
        if (fs.Read(buf[..4]) < 4)
        {
            return DetectedVideoCodec.Unknown;
        }

        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(buf[..4]);
        long entryPos = payloadStart + 8;

        for (uint i = 0; i < entryCount && entryPos + 8 <= boxEnd; i++)
        {
            fs.Position = entryPos;
            if (fs.Read(buf) < 8)
            {
                break;
            }

            uint entrySize = BinaryPrimitives.ReadUInt32BigEndian(buf[..4]);
            string fourCc = Encoding.ASCII.GetString(buf[4..8]);
            if (fourCc is "hvc1" or "hev1" or "dvh1" or "dvhe")
            {
                return DetectedVideoCodec.Hevc;
            }

            if (fourCc is "avc1" or "avc3")
            {
                return DetectedVideoCodec.H264;
            }

            if (entrySize < 8)
            {
                break;
            }

            entryPos += entrySize;
        }

        return DetectedVideoCodec.Unknown;
    }
}

/// <summary>
/// Resolves <c>ffmpeg</c> from bundled <c>native/&lt;rid&gt;/</c> first, then system PATH and Homebrew locations.
/// </summary>
public static class FfmpegLocator
{
    public static string? ResolveExecutable()
    {
        string exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string rid = Runtime.EmbeddedBundleExtractor.ResolveCurrentRid();
        string bundled = Path.Combine(AppContext.BaseDirectory, "native", rid, exeName);
        if (File.Exists(bundled))
        {
            return bundled;
        }

        if (!string.IsNullOrWhiteSpace(Runtime.EmbeddedBundleExtractor.NativeDir))
        {
            string cached = Path.Combine(Runtime.EmbeddedBundleExtractor.NativeDir, exeName);
            if (File.Exists(cached))
            {
                return cached;
            }
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            foreach (string candidate in new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg" })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Default <see cref="IVideoMediaProcessor"/> backed by bundled or system <c>ffmpeg</c>.
/// </summary>
public sealed class FfmpegVideoMediaProcessor : IVideoMediaProcessor
{
    private readonly Lazy<string?> ffmpegPath = new(FfmpegLocator.ResolveExecutable);

    public bool IsAvailable => ffmpegPath.Value is not null;

    public DetectedVideoCodec ProbeVideoCodec(string videoPath) => Mp4CodecProbe.Probe(videoPath);

    public bool TryExtractPosterFrame(string videoPath, Stream outputJpegStream)
    {
        string? ffmpeg = ffmpegPath.Value;
        if (ffmpeg is null)
        {
            return false;
        }

        if (string.Equals(Path.GetExtension(videoPath), ".webp", StringComparison.OrdinalIgnoreCase))
        {
            return TryExtractAtOffset(ffmpeg, videoPath, "0", outputJpegStream);
        }

        if (TryExtractAtOffset(ffmpeg, videoPath, "0.5", outputJpegStream))
        {
            return true;
        }

        return TryExtractAtOffset(ffmpeg, videoPath, "0", outputJpegStream);
    }

    public async Task<bool> TranscodeToH264Async(string inputPath, string outputMp4Path, CancellationToken ct)
    {
        string? ffmpeg = ffmpegPath.Value;
        if (ffmpeg is null)
        {
            return false;
        }

        // Prefer libx264 (GPLv3 / Docker Debian ffmpeg), fall back to libopenh264 (LGPL desktop builds).
        if (await RunTranscodeAsync(ffmpeg, inputPath, outputMp4Path, "libx264", usePresetAndCrf: true, ct).ConfigureAwait(false))
        {
            return true;
        }

        return await RunTranscodeAsync(ffmpeg, inputPath, outputMp4Path, "libopenh264", usePresetAndCrf: false, ct).ConfigureAwait(false);
    }

    private static bool TryExtractAtOffset(string ffmpeg, string videoPath, string seekSeconds, Stream outputJpegStream)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(seekSeconds);
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(videoPath);
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("image2pipe");
            psi.ArgumentList.Add("-vcodec");
            psi.ArgumentList.Add("mjpeg");
            psi.ArgumentList.Add("-");

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            using var buffer = new MemoryStream();
            Task stderrDrain = proc.StandardError.ReadToEndAsync();
            proc.StandardOutput.BaseStream.CopyTo(buffer);

            if (!proc.WaitForExit(15_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            stderrDrain.Wait(1_000);
            if (proc.ExitCode != 0 || buffer.Length < 128)
            {
                return false;
            }

            buffer.Position = 0;
            buffer.CopyTo(outputJpegStream);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> RunTranscodeAsync(
        string ffmpeg,
        string inputPath,
        string outputMp4Path,
        string videoEncoder,
        bool usePresetAndCrf,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(inputPath);
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("0:v:0");
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("0:a:0?");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add(videoEncoder);
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("yuv420p");
            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            if (usePresetAndCrf)
            {
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("veryfast");
                psi.ArgumentList.Add("-crf");
                psi.ArgumentList.Add("23");
            }

            psi.ArgumentList.Add("-c:a");
            psi.ArgumentList.Add("aac");
            psi.ArgumentList.Add("-b:a");
            psi.ArgumentList.Add("128k");
            psi.ArgumentList.Add(outputMp4Path);

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            await stderrTask.ConfigureAwait(false);

            return proc.ExitCode == 0 && File.Exists(outputMp4Path) && new FileInfo(outputMp4Path).Length > 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Lazy H.264 compatibility transcode cache for HEVC Live Photos and videos.
/// Features single-flight deduplication, bounded concurrency, atomic disk writes, and LRU eviction.
/// </summary>
public sealed class VideoTranscodeService
{
    public const string CacheVersion = "v1";

    private readonly IVideoMediaProcessor processor;
    private readonly string cacheRoot;
    private readonly long maxCacheBytes;
    private readonly SemaphoreSlim concurrencyGate = new(2, 2);
    private readonly ConcurrentDictionary<string, Lazy<Task<CachedVideo>>> inflight = new(StringComparer.Ordinal);

    public VideoTranscodeService(
        IVideoMediaProcessor processor,
        string? thumbnailCacheDir = null,
        long maxCacheBytes = 2L * 1024 * 1024 * 1024)
    {
        this.processor = processor;
        string baseDir = string.IsNullOrWhiteSpace(thumbnailCacheDir)
            ? Path.Combine(Path.GetTempPath(), "picharbor-thumbnails")
            : Path.GetFullPath(thumbnailCacheDir);
        this.cacheRoot = Path.Combine(baseDir, "transcode");
        this.maxCacheBytes = maxCacheBytes > 0 ? maxCacheBytes : 2L * 1024 * 1024 * 1024;
    }

    public async Task<CachedVideo> GetH264CompatAsync(string sourcePath, string originalContentType, CancellationToken ct)
    {
        var sourceInfo = new FileInfo(sourcePath);
        if (!sourceInfo.Exists)
        {
            throw new FileNotFoundException("Source video file not found.", sourcePath);
        }

        // Fast path: already H.264 in an MP4/MOV container -> zero transcode.
        DetectedVideoCodec codec = processor.ProbeVideoCodec(sourceInfo.FullName);
        if (codec == DetectedVideoCodec.H264
            && (string.Equals(sourceInfo.Extension, ".mp4", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sourceInfo.Extension, ".mov", StringComparison.OrdinalIgnoreCase)))
        {
            return new CachedVideo(sourceInfo.FullName, "video/mp4", IsTranscoded: false);
        }

        if (!processor.IsAvailable)
        {
            return new CachedVideo(sourceInfo.FullName, originalContentType, IsTranscoded: false);
        }

        string cacheKey = ComputeCacheKey(sourceInfo.FullName, sourceInfo.LastWriteTimeUtc.Ticks, sourceInfo.Length);
        string subDir = Path.Combine(cacheRoot, cacheKey[..2]);
        string cacheFilePath = Path.Combine(subDir, cacheKey + ".mp4");

        if (File.Exists(cacheFilePath))
        {
            TouchAccessTime(cacheFilePath);
            return new CachedVideo(cacheFilePath, "video/mp4", IsTranscoded: true);
        }

        Lazy<Task<CachedVideo>> lazyTask = inflight.GetOrAdd(
            cacheKey,
            _ => new Lazy<Task<CachedVideo>>(() => TranscodeCoreAsync(sourceInfo.FullName, originalContentType, subDir, cacheFilePath, ct)));

        try
        {
            return await lazyTask.Value.ConfigureAwait(false);
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<string, Lazy<Task<CachedVideo>>>(cacheKey, lazyTask));
        }
    }

    private async Task<CachedVideo> TranscodeCoreAsync(
        string sourcePath,
        string originalContentType,
        string subDir,
        string cacheFilePath,
        CancellationToken ct)
    {
        await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(cacheFilePath))
            {
                TouchAccessTime(cacheFilePath);
                return new CachedVideo(cacheFilePath, "video/mp4", IsTranscoded: true);
            }

            Directory.CreateDirectory(subDir);
            EvictIfNeeded();

            string tempPath = Path.Combine(subDir, $"{Path.GetFileNameWithoutExtension(cacheFilePath)}.{Guid.NewGuid():N}.tmp.mp4");
            try
            {
                bool ok = await processor.TranscodeToH264Async(sourcePath, tempPath, ct).ConfigureAwait(false);
                if (!ok || !File.Exists(tempPath))
                {
                    TryDelete(tempPath);
                    return new CachedVideo(sourcePath, originalContentType, IsTranscoded: false);
                }

                File.Move(tempPath, cacheFilePath, overwrite: true);
                return new CachedVideo(cacheFilePath, "video/mp4", IsTranscoded: true);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }
        finally
        {
            concurrencyGate.Release();
        }
    }

    private void EvictIfNeeded()
    {
        if (!Directory.Exists(cacheRoot))
        {
            return;
        }

        try
        {
            var files = new DirectoryInfo(cacheRoot)
                .EnumerateFiles("*.mp4", SearchOption.AllDirectories)
                .Where(f => !f.Name.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            long totalBytes = files.Sum(f => f.Length);
            if (totalBytes < maxCacheBytes)
            {
                return;
            }

            long targetBytes = (long)(maxCacheBytes * 0.8);
            foreach (FileInfo file in files.OrderBy(f => f.LastAccessTimeUtc < f.LastWriteTimeUtc ? f.LastWriteTimeUtc : f.LastAccessTimeUtc))
            {
                if (totalBytes <= targetBytes)
                {
                    break;
                }

                long len = file.Length;
                TryDelete(file.FullName);
                totalBytes -= len;
            }
        }
        catch
        {
        }
    }

    private static string ComputeCacheKey(string fullPath, long mtimeUtcTicks, long sizeBytes)
    {
        string input = $"{CacheVersion}|{fullPath}|{mtimeUtcTicks}|{sizeBytes}|h264";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TouchAccessTime(string path)
    {
        try
        {
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
        }
        catch
        {
        }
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
