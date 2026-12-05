using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.QuickTime;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Util;

namespace PicHarbor.Core.Storage;

/// <summary>Row projected from a member journal for near-duplicate analysis.</summary>
public sealed record NearDuplicateCandidateRow(
    string Root,
    string RelativePath,
    long SizeBytes,
    string? Sha256,
    DateTimeOffset? TakenAt,
    string? CameraModel,
    string DeviceId,
    string DeviceName,
    DateTimeOffset? ArchivedAt,
    int? Width,
    int? Height,
    string? DHash);

/// <summary>Persisted summary of the last near-duplicate scan.</summary>
public sealed record NearDuplicateScanSummary(
    DateTimeOffset ScannedAtUtc,
    int GroupCount,
    int DuplicateItemCount,
    long ReclaimableBytes);

/// <summary>One media item inside a detected near-duplicate group.</summary>
public sealed record NearDuplicateItem(
    string Root,
    string RelativePath,
    string Format,
    long SizeBytes,
    int? Width,
    int? Height,
    string DeviceName,
    DateTimeOffset? TakenAt,
    DateTimeOffset? ArchivedAt,
    bool IsVideo,
    bool HasLiveMotionClip,
    string? PairedMotionRelativePath,
    long PairedMotionSizeBytes,
    string? DHash,
    bool IsRecommendedKeep)
{
    /// <summary>Total bytes reclaimed if this item (including any paired Live Photo motion clip) is recycled.</summary>
    public long TotalSizeBytes => SizeBytes + PairedMotionSizeBytes;
}

/// <summary>A cluster of visually near-duplicate media items with a recommended keeper.</summary>
public sealed record NearDuplicateGroup(
    string GroupId,
    bool IsVideoGroup,
    int MaxHammingDistance,
    IReadOnlyList<NearDuplicateItem> Items);

/// <summary>Phases reported during a near-duplicate scan.</summary>
public enum NearDuplicateScanPhase
{
    /// <summary>Backfilling missing dimensions and recalling candidate pairs.</summary>
    Recalling,
    /// <summary>Computing perceptual dHash and refining candidate pairs.</summary>
    Refining,
}

/// <summary>Structured progress payload for phased near-duplicate scan reporting.</summary>
public sealed record NearDuplicateScanProgress(
    NearDuplicateScanPhase Phase,
    int Completed,
    int Total);

/// <summary>Locates existing PicHarbor disk thumbnail cache files for fast in-process dHash decoding.</summary>
public static class ThumbnailCacheLocator
{
    private const int MinimumUsableThumbnailBytes = 1024;

    /// <summary>Default local thumbnail disk cache directory shared with PicHarbor Gallery.</summary>
    public static string DefaultCacheFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PicHarbor", "Cache", "Thumbnails");

    /// <summary>Computes the MD5 cache key matching PclGalleryWebControl's disk thumbnail cache.</summary>
    public static string ComputeCacheKey(string filePath)
    {
        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(filePath).Ticks; } catch { }
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes($"{filePath.ToLowerInvariant()}_{ticks}"));
        return Convert.ToHexString(hash);
    }

    /// <summary>Returns the cached thumbnail JPEG path if it exists and is valid, otherwise null.</summary>
    public static string? TryFindCachedThumbnail(string originalFilePath, string? cacheFolder = null)
    {
        if (string.IsNullOrWhiteSpace(originalFilePath)) return null;
        string folder = string.IsNullOrWhiteSpace(cacheFolder) ? DefaultCacheFolder : cacheFolder;
        if (!System.IO.Directory.Exists(folder)) return null;

        try
        {
            string key = ComputeCacheKey(originalFilePath);
            string candidate = Path.Combine(folder, key + ".bin");
            var info = new FileInfo(candidate);
            if (info.Exists && info.Length >= MinimumUsableThumbnailBytes)
            {
                return candidate;
            }
        }
        catch
        {
            // Ignore IO / permission errors and fall back to original media decode.
        }

        return null;
    }
}

/// <summary>Full result of a near-duplicate scan.</summary>
public sealed record NearDuplicateScanResult(
    NearDuplicateScanSummary Summary,
    IReadOnlyList<NearDuplicateGroup> Groups);

/// <summary>Platform-neutral decoder abstraction for extracting 9x8 grayscale luma thumbnails and video duration.</summary>
public interface INearDuplicateMediaDecoder
{
    /// <summary>Decodes an image or video keyframe into a 9x8 (72-byte) row-major grayscale luma buffer.</summary>
    bool TryDecodeLuma9x8(string filePath, bool isVideo, out byte[] luma72);

    /// <summary>Extracts video duration in seconds, or null if unavailable.</summary>
    double? TryGetVideoDurationSeconds(string filePath);
}

/// <summary>64-bit difference hash (dHash) utilities for visual similarity refinement.</summary>
public static class PerceptualHash
{
    /// <summary>
    /// Conservative Hamming distance threshold (out of 64 bits, ~9.4%) for still image near-duplicates.
    /// Keeps burst shots with moving subjects or different framings separated while matching re-encoded/resized copies.
    /// </summary>
    public const int DefaultImageDHashMaxDistance = 6;

    /// <summary>
    /// Stricter Hamming distance threshold applied when two photos share the same second but have distinct
    /// sub-second timestamps (typical camera burst), preventing false grouping of rapid burst shots.
    /// </summary>
    public const int SameSecondBurstStrictMaxDistance = 2;

    /// <summary>
    /// Conservative Hamming distance threshold (out of 64 bits, ~12.5%) for video keyframe near-duplicates.
    /// </summary>
    public const int DefaultVideoDHashMaxDistance = 8;

    /// <summary>Computes a 64-bit horizontal gradient dHash from a 9x8 (72-byte) grayscale image.</summary>
    public static ulong ComputeDHash(ReadOnlySpan<byte> luma9x8)
    {
        if (luma9x8.Length < 72)
        {
            throw new ArgumentException("dHash requires at least 72 grayscale bytes (9x8).", nameof(luma9x8));
        }

        ulong hash = 0;
        int bit = 0;
        for (int y = 0; y < 8; y++)
        {
            int rowOffset = y * 9;
            for (int x = 0; x < 8; x++)
            {
                if (luma9x8[rowOffset + x] > luma9x8[rowOffset + x + 1])
                {
                    hash |= 1UL << bit;
                }
                bit++;
            }
        }
        return hash;
    }

    /// <summary>Formats a 64-bit dHash as 16-character lowercase hex.</summary>
    public static string Format(ulong hash) => hash.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>Parses a 16-character hex dHash string.</summary>
    public static bool TryParse(string? hex, out ulong hash)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            hash = 0;
            return false;
        }
        return ulong.TryParse(hex.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hash);
    }

    /// <summary>Computes the Hamming distance (number of differing bits) between two 64-bit hashes.</summary>
    public static int HammingDistance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);
}

/// <summary>
/// Default ffmpeg-backed decoder that extracts a 9x8 grayscale frame directly via pipe (zero temp files)
/// and probes video duration from QuickTime metadata or ffmpeg output.
/// </summary>
public sealed class FfmpegNearDuplicateDecoder : INearDuplicateMediaDecoder
{
    private static readonly Regex DurationRegex = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private readonly Lazy<string?> ffmpegPath;

    /// <summary>Creates a decoder resolving bundled or PATH ffmpeg.</summary>
    public FfmpegNearDuplicateDecoder(string? explicitFfmpegPath = null)
    {
        ffmpegPath = new Lazy<string?>(() => !string.IsNullOrWhiteSpace(explicitFfmpegPath) && File.Exists(explicitFfmpegPath)
            ? explicitFfmpegPath
            : ResolveFfmpeg());
    }

    /// <inheritdoc />
    public bool TryDecodeLuma9x8(string filePath, bool isVideo, out byte[] luma72)
    {
        luma72 = [];
        string? exe = ffmpegPath.Value;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(filePath))
        {
            return false;
        }

        if (isVideo)
        {
            if (RunFfmpegLuma(exe, filePath, seekSeconds: "0.5", out luma72)) return true;
            return RunFfmpegLuma(exe, filePath, seekSeconds: "0", out luma72);
        }

        return RunFfmpegLuma(exe, filePath, seekSeconds: null, out luma72);
    }

    /// <inheritdoc />
    public double? TryGetVideoDurationSeconds(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(filePath);
            var movieHeader = dirs.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
            if (movieHeader is not null &&
                movieHeader.TryGetInt64(QuickTimeMovieHeaderDirectory.TagDuration, out long duration) &&
                movieHeader.TryGetInt64(QuickTimeMovieHeaderDirectory.TagTimeScale, out long timeScale) &&
                timeScale > 0 && duration > 0)
            {
                return (double)duration / timeScale;
            }
        }
        catch
        {
            // Fall through to ffmpeg probe
        }

        string? exe = ffmpegPath.Value;
        if (string.IsNullOrWhiteSpace(exe)) return null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(5000);
            var m = DurationRegex.Match(stderr);
            if (m.Success &&
                int.TryParse(m.Groups[1].Value, out int h) &&
                int.TryParse(m.Groups[2].Value, out int min) &&
                double.TryParse(m.Groups[3].Value, CultureInfo.InvariantCulture, out double sec))
            {
                return h * 3600 + min * 60 + sec;
            }
        }
        catch
        {
            // Best-effort probe
        }

        return null;
    }

    private static bool RunFfmpegLuma(string exe, string filePath, string? seekSeconds, out byte[] luma72)
    {
        luma72 = [];
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-nostdin");
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            if (!string.IsNullOrWhiteSpace(seekSeconds))
            {
                psi.ArgumentList.Add("-ss");
                psi.ArgumentList.Add(seekSeconds);
            }
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("-frames:v");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add("scale=9:8:flags=area,format=gray");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("rawvideo");
            psi.ArgumentList.Add("pipe:1");

            using var proc = Process.Start(psi);
            if (proc is null) return false;
            using var ms = new MemoryStream(72);
            proc.StandardOutput.BaseStream.CopyTo(ms);
            proc.WaitForExit(10_000);
            if (proc.ExitCode == 0 && ms.Length >= 72)
            {
                luma72 = ms.ToArray();
                return true;
            }
        }
        catch
        {
            // Graceful fallback
        }
        return false;
    }

    private static string? ResolveFfmpeg()
    {
        string exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64";
        string[] probeDirs =
        [
            Path.Combine(AppContext.BaseDirectory, "native", rid),
            Path.Combine(AppContext.BaseDirectory, "native"),
            AppContext.BaseDirectory,
        ];
        foreach (string dir in probeDirs)
        {
            string candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate)) return candidate;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Built-in on-demand near-duplicate scanner (never invoked during backup transfer).
/// Recalls candidate pairs via EXIF taken time (±2s) + pixel dimensions + camera model (or duration + resolution for videos),
/// refines via 64-bit dHash (persisted incrementally in SQLite), handles Live Photos as pairs, and recommends keepers.
/// </summary>
public sealed class NearDuplicateScanner
{
    /// <summary>EXIF capture time tolerance in seconds for candidate recall.</summary>
    public const double RecallTimeToleranceSeconds = 2.0;

    /// <summary>Video duration tolerance in seconds for candidate recall.</summary>
    public const double VideoDurationToleranceSeconds = 1.0;

    private readonly INearDuplicateMediaDecoder decoder;
    private readonly int imageMaxDistance;
    private readonly int videoMaxDistance;
    private readonly int maxDegreeOfParallelism;

    /// <summary>Creates a scanner with optional custom decoder, Hamming thresholds, and bounded parallelism (4–8).</summary>
    public NearDuplicateScanner(
        INearDuplicateMediaDecoder? decoder = null,
        int imageMaxDistance = PerceptualHash.DefaultImageDHashMaxDistance,
        int videoMaxDistance = PerceptualHash.DefaultVideoDHashMaxDistance,
        int? maxDegreeOfParallelism = null)
    {
        this.decoder = decoder ?? new FfmpegNearDuplicateDecoder();
        this.imageMaxDistance = imageMaxDistance;
        this.videoMaxDistance = videoMaxDistance;
        this.maxDegreeOfParallelism = maxDegreeOfParallelism is > 0
            ? Math.Clamp(maxDegreeOfParallelism.Value, 1, 16)
            : Math.Clamp(Environment.ProcessorCount, 4, 8);
    }

    /// <summary>Reads the last persisted scan summary for an archive root, if any.</summary>
    public static NearDuplicateScanSummary? GetLastSummary(string archiveRoot)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot) || !File.Exists(TransferJournal.ResolveDatabasePath(archiveRoot)))
        {
            return null;
        }

        using var journal = TransferJournal.OpenReadOnly(archiveRoot);
        return journal.GetLastNearDuplicateSummary();
    }

    /// <summary>Scans an archive (and its online included library members) for visual near-duplicates.</summary>
    public Task<NearDuplicateScanResult> ScanAsync(
        string archiveRoot,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
        => ScanAsync(
            archiveRoot,
            onProgress is null
                ? null
                : (Action<NearDuplicateScanProgress>)(p =>
                {
                    if (p.Phase == NearDuplicateScanPhase.Refining)
                    {
                        onProgress(p.Completed, p.Total);
                    }
                }),
            cancellationToken);

    /// <summary>Scans an archive with phased progress reporting (Recalling / Refining).</summary>
    public Task<NearDuplicateScanResult> ScanAsync(
        string archiveRoot,
        Action<NearDuplicateScanProgress>? onPhaseProgress,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Scan(archiveRoot, onPhaseProgress, cancellationToken), cancellationToken);

    private NearDuplicateScanResult Scan(
        string archiveRoot,
        Action<NearDuplicateScanProgress>? onPhaseProgress,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveRoot);

        var roots = ResolveOnlineRoots(archiveRoot);
        var rawItems = new List<WorkingItem>();

        foreach (string root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(TransferJournal.ResolveDatabasePath(root))) continue;

            IReadOnlyList<NearDuplicateCandidateRow> rows;
            using (var journal = TransferJournal.OpenReadOnly(root))
            {
                rows = journal.ReadNearDuplicateCandidates(root);
            }

            // Pair Live Photos within this member root so we compare only the still image.
            var livePairs = LivePhotoDetector.FindPairs(rows.Select(r => r.RelativePath));
            var motionByStill = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pairedMotionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (img, vid) in livePairs)
            {
                motionByStill[img] = vid;
                pairedMotionPaths.Add(vid);
            }

            var rowByPath = rows.GroupBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                MediaType mediaType = MediaTypeClassifier.Classify(row.RelativePath);
                if (mediaType == MediaType.Other) continue;
                if (mediaType == MediaType.Video && pairedMotionPaths.Contains(row.RelativePath)) continue;

                string fullPath = ArchivePathResolver.Resolve(root, row.RelativePath);
                if (!File.Exists(fullPath)) continue;

                string? pairedMotionPath = null;
                long pairedMotionSize = 0;
                if (motionByStill.TryGetValue(row.RelativePath, out string? motionRel) &&
                    rowByPath.TryGetValue(motionRel, out var motionRow))
                {
                    pairedMotionPath = motionRel;
                    pairedMotionSize = motionRow.SizeBytes;
                }

                rawItems.Add(new WorkingItem
                {
                    Row = row,
                    FullPath = fullPath,
                    IsVideo = mediaType == MediaType.Video,
                    Width = row.Width is > 0 ? row.Width : null,
                    Height = row.Height is > 0 ? row.Height : null,
                    DHashHex = row.DHash,
                    PairedMotionRelativePath = pairedMotionPath,
                    PairedMotionSizeBytes = pairedMotionSize,
                });
            }
        }

        // Phase 1: Bounded-parallel metadata dimension backfill for items lacking cached width/height.
        var needDimensions = rawItems
            .Where(it => it.Width is null or <= 0 || it.Height is null or <= 0)
            .ToList();
        int recallTotal = Math.Max(rawItems.Count, 1);
        onPhaseProgress?.Invoke(new NearDuplicateScanProgress(NearDuplicateScanPhase.Recalling, 0, recallTotal));

        if (needDimensions.Count > 0)
        {
            var probedUpdates = new ConcurrentBag<(string Root, string RelativePath, int Width, int Height)>();
            int probedDone = 0;
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxDegreeOfParallelism,
                CancellationToken = ct
            };

            Parallel.ForEach(needDimensions, parallelOptions, item =>
            {
                if (TryProbeDimensions(item.FullPath, out int probedW, out int probedH))
                {
                    item.Width = probedW;
                    item.Height = probedH;
                    probedUpdates.Add((item.Row.Root, item.Row.RelativePath, probedW, probedH));
                }

                int done = Interlocked.Increment(ref probedDone);
                if (done == 1 || done % 25 == 0 || done == needDimensions.Count)
                {
                    onPhaseProgress?.Invoke(new NearDuplicateScanProgress(
                        NearDuplicateScanPhase.Recalling,
                        done,
                        needDimensions.Count));
                }
            });

            // Persist backfilled dimensions per root.
            foreach (var group in probedUpdates.GroupBy(u => u.Root, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                using var jrn = TransferJournal.Open(group.Key);
                foreach (var u in group)
                {
                    jrn.UpdateMediaFingerprint(u.RelativePath, u.Width, u.Height, null);
                }
            }
        }

        onPhaseProgress?.Invoke(new NearDuplicateScanProgress(NearDuplicateScanPhase.Recalling, recallTotal, recallTotal));

        // Phase 2: Recall candidate pairs (probe video duration only for time-compatible video neighbors).
        var candidatePairs = RecallCandidatePairs(rawItems, ct);

        // Phase 3: Compute & persist dHash incrementally in bounded parallel ONLY for recalled candidates.
        var involvedIndices = new HashSet<int>();
        foreach (var (i, j) in candidatePairs)
        {
            involvedIndices.Add(i);
            involvedIndices.Add(j);
        }

        var indicesToDecode = new List<int>();
        foreach (int idx in involvedIndices)
        {
            var item = rawItems[idx];
            if (PerceptualHash.TryParse(item.DHashHex, out ulong parsed))
            {
                item.DHashValue = parsed;
            }
            else
            {
                indicesToDecode.Add(idx);
            }
        }

        int totalToHash = involvedIndices.Count;
        int alreadyHashed = totalToHash - indicesToDecode.Count;
        int processed = alreadyHashed;
        onPhaseProgress?.Invoke(new NearDuplicateScanProgress(NearDuplicateScanPhase.Refining, processed, totalToHash));

        if (indicesToDecode.Count > 0)
        {
            var dbLock = new object();
            var journalsByRoot = new Dictionary<string, TransferJournal>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxDegreeOfParallelism,
                    CancellationToken = ct
                };

                Parallel.ForEach(indicesToDecode, parallelOptions, idx =>
                {
                    var item = rawItems[idx];
                    if (decoder.TryDecodeLuma9x8(item.FullPath, item.IsVideo, out byte[] luma72))
                    {
                        ulong parsed = PerceptualHash.ComputeDHash(luma72);
                        string hex = PerceptualHash.Format(parsed);
                        item.DHashHex = hex;
                        item.DHashValue = parsed;

                        // Incremental persistence so cancelling a scan preserves completed hashes.
                        lock (dbLock)
                        {
                            if (!journalsByRoot.TryGetValue(item.Row.Root, out var jrn))
                            {
                                jrn = TransferJournal.Open(item.Row.Root);
                                journalsByRoot[item.Row.Root] = jrn;
                            }
                            jrn.UpdateMediaFingerprint(item.Row.RelativePath, item.Width, item.Height, hex);
                        }
                    }

                    int done = Interlocked.Increment(ref processed);
                    if (done == 1 || done % 5 == 0 || done == totalToHash)
                    {
                        onPhaseProgress?.Invoke(new NearDuplicateScanProgress(
                            NearDuplicateScanPhase.Refining,
                            done,
                            totalToHash));
                    }
                });
            }
            finally
            {
                foreach (var jrn in journalsByRoot.Values) jrn.Dispose();
            }
        }

        // Refine pairs via dHash + burst-shot safeguard.
        var acceptedPairs = new List<(int A, int B, int Distance)>();
        foreach (var (i, j) in candidatePairs)
        {
            ct.ThrowIfCancellationRequested();
            var a = rawItems[i];
            var b = rawItems[j];
            if (a.DHashValue is null || b.DHashValue is null) continue;

            int distance = PerceptualHash.HammingDistance(a.DHashValue.Value, b.DHashValue.Value);
            int maxAllowed = a.IsVideo
                ? videoMaxDistance
                : IsDistinctSubSecondBurst(a, b)
                    ? Math.Min(imageMaxDistance, PerceptualHash.SameSecondBurstStrictMaxDistance)
                    : imageMaxDistance;

            if (distance <= maxAllowed)
            {
                acceptedPairs.Add((i, j, distance));
            }
        }

        var groups = BuildGroups(rawItems, acceptedPairs);
        int dupItemCount = groups.Sum(g => g.Items.Count - 1);
        long reclaimable = groups.Sum(g => g.Items.Where(it => !it.IsRecommendedKeep).Sum(it => it.TotalSizeBytes));
        var summary = new NearDuplicateScanSummary(DateTimeOffset.UtcNow, groups.Count, dupItemCount, reclaimable);

        if (File.Exists(TransferJournal.ResolveDatabasePath(archiveRoot)))
        {
            using var primaryJournal = TransferJournal.Open(archiveRoot);
            primaryJournal.SaveLastNearDuplicateSummary(summary);
        }

        return new NearDuplicateScanResult(summary, groups);
    }

    /// <summary>
    /// Pure in-memory evaluation helper for unit testing recall, burst-shot safeguard, dHash refinement,
    /// and keep-recommendation ordering without touching SQLite or disk.
    /// </summary>
    internal static IReadOnlyList<NearDuplicateGroup> EvaluateCandidates(
        IReadOnlyList<NearDuplicateTestCandidate> candidates,
        int imageMaxDistance = PerceptualHash.DefaultImageDHashMaxDistance,
        int videoMaxDistance = PerceptualHash.DefaultVideoDHashMaxDistance)
    {
        var items = candidates.Select(c => new WorkingItem
        {
            Row = new NearDuplicateCandidateRow(
                c.Root,
                c.RelativePath,
                c.SizeBytes,
                c.Sha256,
                c.TakenAt,
                c.CameraModel,
                c.DeviceName,
                c.DeviceName,
                c.ArchivedAt,
                c.Width,
                c.Height,
                c.DHash.HasValue ? PerceptualHash.Format(c.DHash.Value) : null),
            FullPath = c.RelativePath,
            IsVideo = c.IsVideo,
            Width = c.Width,
            Height = c.Height,
            DHashValue = c.DHash,
            DHashHex = c.DHash.HasValue ? PerceptualHash.Format(c.DHash.Value) : null,
            VideoDurationSeconds = c.VideoDurationSeconds,
            SubSecTimeOriginal = c.SubSecTimeOriginal,
            SubSecProbed = true,
            PairedMotionRelativePath = c.PairedMotionRelativePath,
            PairedMotionSizeBytes = c.PairedMotionSizeBytes,
        }).ToList();

        var pairs = RecallCandidatePairsCore(items, probeDuration: null, CancellationToken.None);
        var accepted = new List<(int A, int B, int Distance)>();
        foreach (var (i, j) in pairs)
        {
            var a = items[i];
            var b = items[j];
            if (a.DHashValue is null || b.DHashValue is null) continue;
            int dist = PerceptualHash.HammingDistance(a.DHashValue.Value, b.DHashValue.Value);
            int maxAllowed = a.IsVideo
                ? videoMaxDistance
                : IsDistinctSubSecondBurst(a, b)
                    ? Math.Min(imageMaxDistance, PerceptualHash.SameSecondBurstStrictMaxDistance)
                    : imageMaxDistance;
            if (dist <= maxAllowed)
            {
                accepted.Add((i, j, dist));
            }
        }

        return BuildGroups(items, accepted);
    }

    /// <summary>
    /// Recommends which item to keep in a near-duplicate group:
    /// Original format priority &gt; Higher resolution &gt; Complete Live Photo pair &gt; Earliest archived.
    /// </summary>
    public static int SelectRecommendedKeeperIndex(IReadOnlyList<NearDuplicateItem> items)
    {
        if (items.Count == 0) return -1;
        int bestIdx = 0;
        for (int i = 1; i < items.Count; i++)
        {
            if (CompareKeepPriority(items[i], items[bestIdx]) < 0)
            {
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static int CompareKeepPriority(NearDuplicateItem a, NearDuplicateItem b)
    {
        // 1. Original format priority (higher is better -> negative means 'a' wins)
        int fmt = FormatPriority(b.Format, b.IsVideo).CompareTo(FormatPriority(a.Format, a.IsVideo));
        if (fmt != 0) return fmt;

        // 2. Higher pixel resolution (width * height)
        long areaA = (long)(a.Width ?? 0) * (a.Height ?? 0);
        long areaB = (long)(b.Width ?? 0) * (b.Height ?? 0);
        int res = areaB.CompareTo(areaA);
        if (res != 0) return res;

        // 3. Complete Live Photo pair
        int live = b.HasLiveMotionClip.CompareTo(a.HasLiveMotionClip);
        if (live != 0) return live;

        // 4. Earliest archived
        DateTimeOffset archA = a.ArchivedAt ?? DateTimeOffset.MaxValue;
        DateTimeOffset archB = b.ArchivedAt ?? DateTimeOffset.MaxValue;
        int arch = archA.CompareTo(archB);
        if (arch != 0) return arch;

        // 5. Larger file size as tie-breaker, then deterministic path order
        int size = b.SizeBytes.CompareTo(a.SizeBytes);
        if (size != 0) return size;

        return StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
    }

    internal static int FormatPriority(string format, bool isVideo)
    {
        string ext = (format ?? string.Empty).Trim().TrimStart('.').ToUpperInvariant();
        if (isVideo)
        {
            return ext switch
            {
                "MOV" => 3,
                "MP4" or "M4V" => 2,
                _ => 1,
            };
        }

        return ext switch
        {
            "DNG" or "RAW" or "CR2" or "CR3" or "NEF" or "ARW" or "ORF" or "RAF" => 5,
            "HEIC" or "HEIF" => 4,
            "PNG" or "TIF" or "TIFF" => 3,
            "JPG" or "JPEG" or "JFIF" => 2,
            _ => 1,
        };
    }

    private List<(int A, int B)> RecallCandidatePairs(List<WorkingItem> items, CancellationToken ct)
        => RecallCandidatePairsCore(items, path => decoder.TryGetVideoDurationSeconds(path), ct);

    private static List<(int A, int B)> RecallCandidatePairsCore(
        List<WorkingItem> items,
        Func<string, double?>? probeDuration,
        CancellationToken ct)
    {
        var pairs = new List<(int A, int B)>();

        // 1. Images: recall by (normalized camera model, width, height) + EXIF taken time within ±2s
        var imageBuckets = new Dictionary<(string Camera, int W, int H), List<int>>();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.IsVideo || it.Row.TakenAt is null || it.Width is null or <= 0 || it.Height is null or <= 0) continue;
            var key = (NormalizeCamera(it.Row.CameraModel), it.Width.Value, it.Height.Value);
            if (!imageBuckets.TryGetValue(key, out var bucket))
            {
                bucket = new List<int>();
                imageBuckets[key] = bucket;
            }
            bucket.Add(i);
        }

        foreach (var bucket in imageBuckets.Values)
        {
            if (bucket.Count < 2) continue;
            bucket.Sort((a, b) => items[a].Row.TakenAt!.Value.CompareTo(items[b].Row.TakenAt!.Value));
            for (int i = 0; i < bucket.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                int idxA = bucket[i];
                DateTimeOffset tA = items[idxA].Row.TakenAt!.Value;
                for (int j = i + 1; j < bucket.Count; j++)
                {
                    int idxB = bucket[j];
                    double dt = Math.Abs((items[idxB].Row.TakenAt!.Value - tA).TotalSeconds);
                    if (dt > RecallTimeToleranceSeconds) break;
                    pairs.Add((idxA, idxB));
                }
            }
        }

        // 2. Videos: recall by (width, height) + duration within ±1s (and taken time within ±2s when both present)
        var videoBuckets = new Dictionary<(int W, int H), List<int>>();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (!it.IsVideo || it.Width is null or <= 0 || it.Height is null or <= 0) continue;
            var key = (it.Width.Value, it.Height.Value);
            if (!videoBuckets.TryGetValue(key, out var bucket))
            {
                bucket = new List<int>();
                videoBuckets[key] = bucket;
            }
            bucket.Add(i);
        }

        foreach (var bucket in videoBuckets.Values)
        {
            if (bucket.Count < 2) continue;

            // Pre-filter time-compatible video pairs before probing duration so unrelated videos
            // sharing a common resolution (e.g., 1920x1080) do not trigger unnecessary duration probes.
            var timeCompatiblePairs = new List<(int A, int B)>();
            var indicesNeedingDuration = new HashSet<int>();
            for (int i = 0; i < bucket.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                int idxA = bucket[i];
                var a = items[idxA];
                for (int j = i + 1; j < bucket.Count; j++)
                {
                    int idxB = bucket[j];
                    var b = items[idxB];
                    if (a.Row.TakenAt is not null && b.Row.TakenAt is not null &&
                        Math.Abs((a.Row.TakenAt.Value - b.Row.TakenAt.Value).TotalSeconds) > RecallTimeToleranceSeconds)
                    {
                        continue;
                    }
                    timeCompatiblePairs.Add((idxA, idxB));
                    indicesNeedingDuration.Add(idxA);
                    indicesNeedingDuration.Add(idxB);
                }
            }

            if (timeCompatiblePairs.Count == 0) continue;

            if (probeDuration is not null && indicesNeedingDuration.Count > 0)
            {
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 4, 8),
                    CancellationToken = ct
                };
                Parallel.ForEach(indicesNeedingDuration, parallelOptions, idx =>
                {
                    items[idx].VideoDurationSeconds ??= probeDuration(items[idx].FullPath);
                });
            }

            foreach (var (idxA, idxB) in timeCompatiblePairs)
            {
                var a = items[idxA];
                var b = items[idxB];
                if (a.VideoDurationSeconds is null or <= 0 || b.VideoDurationSeconds is null or <= 0) continue;
                if (Math.Abs(a.VideoDurationSeconds.Value - b.VideoDurationSeconds.Value) > VideoDurationToleranceSeconds) continue;
                pairs.Add((idxA, idxB));
            }
        }

        return pairs;
    }

    private static bool IsDistinctSubSecondBurst(WorkingItem a, WorkingItem b)
    {
        if (a.Row.TakenAt is null || b.Row.TakenAt is null) return false;
        double dt = Math.Abs((a.Row.TakenAt.Value - b.Row.TakenAt.Value).TotalSeconds);
        if (dt > 0.0 && dt < 1.0)
        {
            // Different sub-second timestamps within the same second -> burst shot.
            return true;
        }

        // Check EXIF SubSecTimeOriginal if timestamps were truncated to whole seconds.
        if (dt == 0.0)
        {
            EnsureSubSecProbed(a);
            EnsureSubSecProbed(b);
            if (!string.IsNullOrWhiteSpace(a.SubSecTimeOriginal) &&
                !string.IsNullOrWhiteSpace(b.SubSecTimeOriginal) &&
                !string.Equals(a.SubSecTimeOriginal, b.SubSecTimeOriginal, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureSubSecProbed(WorkingItem item)
    {
        if (item.SubSecProbed) return;
        item.SubSecProbed = true;
        if (string.IsNullOrWhiteSpace(item.FullPath) || !File.Exists(item.FullPath)) return;
        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(item.FullPath);
            var subIfd = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            item.SubSecTimeOriginal = subIfd?.GetString(ExifDirectoryBase.TagSubsecondTimeOriginal)?.Trim();
        }
        catch
        {
            // Best-effort probe
        }
    }

    private static IReadOnlyList<NearDuplicateGroup> BuildGroups(
        List<WorkingItem> items,
        List<(int A, int B, int Distance)> acceptedPairs)
    {
        if (acceptedPairs.Count == 0) return [];

        int[] parent = Enumerable.Range(0, items.Count).ToArray();
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[rb] = ra;
        }

        var maxDistByEdge = new Dictionary<int, int>();
        foreach (var (a, b, dist) in acceptedPairs)
        {
            Union(a, b);
        }

        var clusters = new Dictionary<int, List<int>>();
        var involved = new HashSet<int>();
        foreach (var (a, b, dist) in acceptedPairs)
        {
            involved.Add(a);
            involved.Add(b);
            int root = Find(a);
            maxDistByEdge[root] = Math.Max(maxDistByEdge.GetValueOrDefault(root), dist);
        }

        foreach (int idx in involved)
        {
            int root = Find(idx);
            if (!clusters.TryGetValue(root, out var list))
            {
                list = new List<int>();
                clusters[root] = list;
            }
            list.Add(idx);
        }

        var groups = new List<NearDuplicateGroup>();
        int groupIndex = 1;
        foreach (var (rootId, memberIndices) in clusters.OrderByDescending(kv => kv.Value.Sum(i => items[i].Row.SizeBytes)))
        {
            if (memberIndices.Count < 2) continue;

            var draftItems = memberIndices.Select(i =>
            {
                var it = items[i];
                string ext = Path.GetExtension(it.Row.RelativePath).TrimStart('.').ToUpperInvariant();
                return new NearDuplicateItem(
                    Root: it.Row.Root,
                    RelativePath: it.Row.RelativePath,
                    Format: string.IsNullOrEmpty(ext) ? "UNKNOWN" : ext,
                    SizeBytes: it.Row.SizeBytes,
                    Width: it.Width,
                    Height: it.Height,
                    DeviceName: string.IsNullOrWhiteSpace(it.Row.DeviceName) ? it.Row.DeviceId : it.Row.DeviceName,
                    TakenAt: it.Row.TakenAt,
                    ArchivedAt: it.Row.ArchivedAt,
                    IsVideo: it.IsVideo,
                    HasLiveMotionClip: !string.IsNullOrWhiteSpace(it.PairedMotionRelativePath),
                    PairedMotionRelativePath: it.PairedMotionRelativePath,
                    PairedMotionSizeBytes: it.PairedMotionSizeBytes,
                    DHash: it.DHashHex,
                    IsRecommendedKeep: false);
            }).ToList();

            int keeperIdx = SelectRecommendedKeeperIndex(draftItems);
            var finalized = new List<NearDuplicateItem>(draftItems.Count);
            for (int i = 0; i < draftItems.Count; i++)
            {
                finalized.Add(draftItems[i] with { IsRecommendedKeep = i == keeperIdx });
            }
            // Place recommended keeper first for clean side-by-side presentation.
            finalized = finalized.OrderByDescending(x => x.IsRecommendedKeep).ThenByDescending(x => x.TotalSizeBytes).ToList();

            groups.Add(new NearDuplicateGroup(
                GroupId: $"nd-{groupIndex++}",
                IsVideoGroup: finalized[0].IsVideo,
                MaxHammingDistance: maxDistByEdge.GetValueOrDefault(rootId),
                Items: finalized));
        }

        return groups;
    }

    private static List<string> ResolveOnlineRoots(string archiveRoot)
    {
        if (File.Exists(Path.Combine(archiveRoot, TransferJournal.MetadataFolderName, "library.json")))
        {
            var catalog = new LibraryCatalog(archiveRoot);
            return catalog.Members
                .Select(m => m.Root)
                .Where(System.IO.Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return System.IO.Directory.Exists(archiveRoot) ? [archiveRoot] : [];
    }

    private static string NormalizeCamera(string? camera)
        => string.IsNullOrWhiteSpace(camera) ? string.Empty : camera.Trim().ToUpperInvariant();

    private static bool TryProbeDimensions(string filePath, out int width, out int height)
    {
        width = 0;
        height = 0;
        string ext = Path.GetExtension(filePath);
        if (ext.Equals(".heic", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".heif", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".m4v", StringComparison.OrdinalIgnoreCase))
        {
            if (IsoBmffDimensions.TryReadDisplaySize(filePath, out int isoW, out int isoH) && isoW > 0 && isoH > 0)
            {
                width = isoW;
                height = isoH;
                return true;
            }
        }

        try
        {
            var dirs = ImageMetadataReader.ReadMetadata(filePath);
            var jpeg = dirs.OfType<JpegDirectory>().FirstOrDefault();
            if (jpeg is not null && jpeg.TryGetInt32(JpegDirectory.TagImageWidth, out int jw) && jpeg.TryGetInt32(JpegDirectory.TagImageHeight, out int jh) && jw > 0 && jh > 0)
            {
                width = jw; height = jh; return true;
            }

            var png = dirs.OfType<PngDirectory>().FirstOrDefault();
            if (png is not null && png.TryGetInt32(PngDirectory.TagImageWidth, out int pw) && png.TryGetInt32(PngDirectory.TagImageHeight, out int ph) && pw > 0 && ph > 0)
            {
                width = pw; height = ph; return true;
            }

            var exifSub = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            if (exifSub is not null &&
                exifSub.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out int ew) &&
                exifSub.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out int eh) && ew > 0 && eh > 0)
            {
                width = ew; height = eh; return true;
            }

            var qtTrack = dirs.OfType<QuickTimeTrackHeaderDirectory>().FirstOrDefault();
            if (qtTrack is not null &&
                qtTrack.TryGetInt32(QuickTimeTrackHeaderDirectory.TagWidth, out int vw) &&
                qtTrack.TryGetInt32(QuickTimeTrackHeaderDirectory.TagHeight, out int vh) && vw > 0 && vh > 0)
            {
                width = vw; height = vh; return true;
            }
        }
        catch
        {
            // Best-effort probe
        }

        return false;
    }

    private sealed class WorkingItem
    {
        public required NearDuplicateCandidateRow Row { get; init; }
        public required string FullPath { get; init; }
        public bool IsVideo { get; init; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public string? DHashHex { get; set; }
        public ulong? DHashValue { get; set; }
        public double? VideoDurationSeconds { get; set; }
        public string? SubSecTimeOriginal { get; set; }
        public bool SubSecProbed { get; set; }
        public string? PairedMotionRelativePath { get; init; }
        public long PairedMotionSizeBytes { get; init; }
    }
}

/// <summary>In-memory candidate input for unit testing <see cref="NearDuplicateScanner"/>.</summary>
internal sealed record NearDuplicateTestCandidate(
    string Root,
    string RelativePath,
    long SizeBytes,
    string? Sha256,
    DateTimeOffset? TakenAt,
    string? CameraModel,
    string DeviceName,
    DateTimeOffset? ArchivedAt,
    int? Width,
    int? Height,
    ulong? DHash,
    bool IsVideo = false,
    double? VideoDurationSeconds = null,
    string? SubSecTimeOriginal = null,
    string? PairedMotionRelativePath = null,
    long PairedMotionSizeBytes = 0);
