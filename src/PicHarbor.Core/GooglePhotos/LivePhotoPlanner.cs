using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace PicHarbor.Core.GooglePhotos;

/// <summary>Canonical warning codes aligned with mobile PicHarbor live_plan.plan_live.</summary>
public static class LivePlanWarningCodes
{
    /// <summary>Live Photo pair is incomplete or identifiers do not match.</summary>
    public const string PairIncomplete = "LIVE_PAIR_INCOMPLETE";

    /// <summary>Multiple candidate images or videos share the same stem.</summary>
    public const string PairAmbiguous = "LIVE_PAIR_AMBIGUOUS";

    /// <summary>Motion Photo marker is present but embedded video structure could not be confirmed.</summary>
    public const string MotionStructureUnknown = "MOTION_STRUCTURE_UNKNOWN";

    /// <summary>Embedded Motion Photo and standalone companion video coexist under the same stem.</summary>
    public const string MixedRepresentations = "LIVE_MIXED_REPRESENTATIONS";
}

/// <summary>Per-group upload decision produced by <see cref="LivePhotoPlanner"/>.</summary>
public enum LivePlanKind
{
    /// <summary>Ordinary single-file upload.</summary>
    Raw,

    /// <summary>Confirmed embedded Motion Photo uploaded directly without remuxing.</summary>
    MotionPhoto,

    /// <summary>Verified Apple Live Photo still + video pair.</summary>
    ApplePair,
}

/// <summary>Immutable source fingerprint binding a frozen plan or route to exact file contents.</summary>
public sealed record FileSourceFingerprint(string Path, long SizeBytes, string Sha256)
{
    /// <summary>Computes the size and SHA-256 fingerprint for <paramref name="path"/>.</summary>
    public static FileSourceFingerprint Compute(string path)
    {
        var info = new FileInfo(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        string sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return new FileSourceFingerprint(path, info.Length, sha);
    }

    /// <summary>Returns true when the file on disk still matches this fingerprint.</summary>
    public bool MatchesCurrentFile()
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists || info.Length != SizeBytes) return false;
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return sha.Equals(Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Structured warning emitted when automatic detection degrades conservatively.</summary>
public sealed record LivePlanWarning(string Code, string FilePath, string Detail);

/// <summary>One frozen planned upload unit.</summary>
public sealed record LivePlanEntry(
    LivePlanKind Kind,
    GooglePhotosPreparedFile Primary,
    GooglePhotosPreparedFile? Companion,
    string? ContentIdentifier,
    IReadOnlyList<FileSourceFingerprint> Fingerprints)
{
    /// <summary>Composite fingerprint key across all participating source files.</summary>
    public string FingerprintKey =>
        string.Join("|", Fingerprints.Select(f => $"{f.Path}:{f.SizeBytes}:{f.Sha256}"));

    /// <summary>Returns true when all source files in this entry are unchanged on disk.</summary>
    public bool SourcesUnchanged() => Fingerprints.All(f => f.MatchesCurrentFile());
}

/// <summary>Complete frozen live-photo plan for a sync batch.</summary>
public sealed record LivePhotoPlanResult(
    IReadOnlyList<LivePlanEntry> Entries,
    IReadOnlyList<LivePlanWarning> Warnings)
{
    /// <summary>Files uploaded directly (Raw and confirmed MotionPhoto).</summary>
    public List<GooglePhotosPreparedFile> DirectUploadFiles =>
        Entries.Where(e => e.Kind is LivePlanKind.Raw or LivePlanKind.MotionPhoto)
               .Select(e => e.Primary)
               .ToList();

    /// <summary>Verified Apple Live Photo pairs.</summary>
    public List<LivePlanEntry> ApplePairs =>
        Entries.Where(e => e.Kind == LivePlanKind.ApplePair).ToList();

    /// <summary>Returns true when every planned entry still matches its source files on disk.</summary>
    public bool AllSourcesUnchanged() => Entries.All(e => e.SourcesUnchanged());
}

/// <summary>
/// Per-pair commit route freezer: decides <c>joint</c> vs <c>reconcile</c> once based on whether
/// the still already exists in Google Photos, binds it to the pair's source fingerprints, and
/// guarantees retries never switch routes unless source files change.
/// </summary>
public sealed class LivePairRouteFreezeStore
{
    private readonly ConcurrentDictionary<string, string> frozenRoutes = new(StringComparer.Ordinal);

    /// <summary>Returns the previously frozen route for <paramref name="pairEntry"/> or freezes a new one.</summary>
    public string GetOrFreezeRoute(LivePlanEntry pairEntry, Func<bool> stillExistsInCloud)
    {
        ArgumentNullException.ThrowIfNull(pairEntry);
        if (pairEntry.Kind != LivePlanKind.ApplePair)
        {
            throw new InvalidOperationException("Route freeze only applies to ApplePair entries.");
        }

        string key = pairEntry.FingerprintKey;
        if (frozenRoutes.TryGetValue(key, out string? existing))
        {
            return existing;
        }

        string chosen = stillExistsInCloud() ? "reconcile" : "joint";
        return frozenRoutes.GetOrAdd(key, chosen);
    }

    /// <summary>Gets the frozen route for <paramref name="pairEntry"/> if one has already been recorded.</summary>
    public bool TryGetFrozenRoute(LivePlanEntry pairEntry, out string? route) =>
        frozenRoutes.TryGetValue(pairEntry.FingerprintKey, out route);

    /// <summary>Records the frozen commit route (<c>joint</c> or <c>reconcile</c>) for <paramref name="pairEntry"/>.</summary>
    public void RecordFrozenRoute(LivePlanEntry pairEntry, string route)
    {
        if (route is "joint" or "reconcile")
        {
            frozenRoutes.TryAdd(pairEntry.FingerprintKey, route);
        }
    }

    /// <summary>Clears all frozen routes.</summary>
    public void Clear() => frozenRoutes.Clear();
}

/// <summary>
/// Automatic per-group Live Photo planner aligned with mobile PicHarbor's <c>live_plan.plan_live</c>.
/// </summary>
public static class LivePhotoPlanner
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".jpg", ".jpeg",
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4",
    };

    /// <summary>
    /// Plans upload units for <paramref name="files"/> under the Automatic strategy, binding every
    /// entry to source file size + SHA-256 fingerprints.
    /// </summary>
    public static LivePhotoPlanResult PlanAutomatic(
        IReadOnlyList<GooglePhotosPreparedFile> files,
        Func<string, string?>? contentIdentifierReader = null,
        Func<string, MotionContainerState>? motionInspector = null)
    {
        contentIdentifierReader ??= LivePhotoMetadataReader.ReadContentIdentifier;
        motionInspector ??= LivePhotoMetadataReader.InspectMotionContainer;

        var entries = new List<LivePlanEntry>();
        var warnings = new List<LivePlanWarning>();
        var groups = new Dictionary<string, List<GooglePhotosPreparedFile>>(StringComparer.OrdinalIgnoreCase);
        var groupOrder = new List<string>();
        var nonMediaFiles = new List<GooglePhotosPreparedFile>();

        foreach (GooglePhotosPreparedFile file in files)
        {
            string ext = Path.GetExtension(file.Path);
            if (!ImageExtensions.Contains(ext) && !VideoExtensions.Contains(ext))
            {
                nonMediaFiles.Add(file);
                continue;
            }

            string dir = Path.GetDirectoryName(file.Path) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(file.Path);
            string key = dir + "|" + stem;
            if (!groups.TryGetValue(key, out List<GooglePhotosPreparedFile>? list))
            {
                list = [];
                groups[key] = list;
                groupOrder.Add(key);
            }
            list.Add(file);
        }

        foreach (GooglePhotosPreparedFile other in nonMediaFiles)
        {
            entries.Add(MakeSingleEntry(LivePlanKind.Raw, other, null));
        }

        foreach (string key in groupOrder)
        {
            List<GooglePhotosPreparedFile> group = groups[key];
            var images = group.Where(f => ImageExtensions.Contains(Path.GetExtension(f.Path))).ToList();
            var videos = group.Where(f => VideoExtensions.Contains(Path.GetExtension(f.Path))).ToList();

            var motionStates = images.ToDictionary(f => f.Path, f => motionInspector(f.Path), StringComparer.OrdinalIgnoreCase);
            var ids = group.ToDictionary(f => f.Path, f => contentIdentifierReader(f.Path), StringComparer.OrdinalIgnoreCase);

            bool hasAnyMotionMarker = motionStates.Values.Any(s => s != MotionContainerState.None);

            // Case 1: Mixed representations (embedded motion photo + standalone video in same stem)
            if (hasAnyMotionMarker && videos.Count > 0)
            {
                warnings.Add(new LivePlanWarning(
                    LivePlanWarningCodes.MixedRepresentations,
                    images[0].Path,
                    "Mixed embedded motion photo and standalone companion video under the same stem."));

                foreach (GooglePhotosPreparedFile img in images)
                {
                    AddSingleImageDecision(img, motionStates[img.Path], ids[img.Path], entries, warnings, emitIncompleteIfIdPresent: false);
                }
                foreach (GooglePhotosPreparedFile vid in videos)
                {
                    entries.Add(MakeSingleEntry(LivePlanKind.Raw, vid, ids[vid.Path]));
                }
                continue;
            }

            // Case 2: Ambiguous stem (>1 image or >1 video when pairing or identifiers exist)
            if ((images.Count > 1 || videos.Count > 1) && (images.Count > 0 && videos.Count > 0 || ids.Values.Any(v => !string.IsNullOrWhiteSpace(v))))
            {
                warnings.Add(new LivePlanWarning(
                    LivePlanWarningCodes.PairAmbiguous,
                    group[0].Path,
                    $"Ambiguous Live Photo stem ({images.Count} image(s), {videos.Count} video(s))."));

                foreach (GooglePhotosPreparedFile img in images)
                {
                    AddSingleImageDecision(img, motionStates[img.Path], ids[img.Path], entries, warnings, emitIncompleteIfIdPresent: false);
                }
                foreach (GooglePhotosPreparedFile vid in videos)
                {
                    entries.Add(MakeSingleEntry(LivePlanKind.Raw, vid, ids[vid.Path]));
                }
                continue;
            }

            // Case 3: Exactly 1 image + 1 video (candidate Apple Live Photo pair)
            if (images.Count == 1 && videos.Count == 1)
            {
                GooglePhotosPreparedFile img = images[0];
                GooglePhotosPreparedFile vid = videos[0];
                string? imgId = ids[img.Path];
                string? vidId = ids[vid.Path];

                if (!string.IsNullOrWhiteSpace(imgId)
                    && !string.IsNullOrWhiteSpace(vidId)
                    && imgId.Equals(vidId, StringComparison.OrdinalIgnoreCase))
                {
                    entries.Add(new LivePlanEntry(
                        LivePlanKind.ApplePair,
                        img,
                        vid,
                        imgId,
                        [FingerprintOf(img), FingerprintOf(vid)]));
                }
                else
                {
                    warnings.Add(new LivePlanWarning(
                        LivePlanWarningCodes.PairIncomplete,
                        img.Path,
                        "Matching Apple Content Identifier missing or mismatched; uploading still and video separately."));
                    entries.Add(MakeSingleEntry(LivePlanKind.Raw, img, imgId));
                    entries.Add(MakeSingleEntry(LivePlanKind.Raw, vid, vidId));
                }
                continue;
            }

            // Case 4: Images only
            foreach (GooglePhotosPreparedFile img in images)
            {
                AddSingleImageDecision(img, motionStates[img.Path], ids[img.Path], entries, warnings, emitIncompleteIfIdPresent: true);
            }

            // Case 5: Videos only
            foreach (GooglePhotosPreparedFile vid in videos)
            {
                string? vidId = ids[vid.Path];
                if (!string.IsNullOrWhiteSpace(vidId))
                {
                    warnings.Add(new LivePlanWarning(
                        LivePlanWarningCodes.PairIncomplete,
                        vid.Path,
                        "Companion still photo is missing for Apple Live Photo video."));
                }
                entries.Add(MakeSingleEntry(LivePlanKind.Raw, vid, vidId));
            }
        }

        return new LivePhotoPlanResult(entries, warnings);
    }

    /// <summary>
    /// Reuses an existing frozen plan if all source file sizes and SHA-256 hashes still match;
    /// otherwise re-plans from current files.
    /// </summary>
    public static LivePhotoPlanResult ReuseOrReplan(
        LivePhotoPlanResult? existingPlan,
        IReadOnlyList<GooglePhotosPreparedFile> files,
        Func<string, string?>? contentIdentifierReader = null,
        Func<string, MotionContainerState>? motionInspector = null)
    {
        if (existingPlan is not null
            && existingPlan.Entries.Sum(e => e.Fingerprints.Count) == files.Count
            && existingPlan.AllSourcesUnchanged())
        {
            return existingPlan;
        }

        return PlanAutomatic(files, contentIdentifierReader, motionInspector);
    }

    private static void AddSingleImageDecision(
        GooglePhotosPreparedFile img,
        MotionContainerState motionState,
        string? imgId,
        List<LivePlanEntry> entries,
        List<LivePlanWarning> warnings,
        bool emitIncompleteIfIdPresent)
    {
        if (motionState == MotionContainerState.ConfirmedMotionPhoto)
        {
            entries.Add(MakeSingleEntry(LivePlanKind.MotionPhoto, img, imgId));
            return;
        }

        if (motionState == MotionContainerState.UnknownMotionStructure)
        {
            warnings.Add(new LivePlanWarning(
                LivePlanWarningCodes.MotionStructureUnknown,
                img.Path,
                "Embedded motion photo marker found, but video structure could not be confirmed; uploading as raw."));
            entries.Add(MakeSingleEntry(LivePlanKind.Raw, img, imgId));
            return;
        }

        if (emitIncompleteIfIdPresent && !string.IsNullOrWhiteSpace(imgId))
        {
            warnings.Add(new LivePlanWarning(
                LivePlanWarningCodes.PairIncomplete,
                img.Path,
                "Companion video is missing for Apple Live Photo still."));
        }

        entries.Add(MakeSingleEntry(LivePlanKind.Raw, img, imgId));
    }

    private static LivePlanEntry MakeSingleEntry(LivePlanKind kind, GooglePhotosPreparedFile file, string? id) =>
        new(kind, file, null, id, [FingerprintOf(file)]);

    private static FileSourceFingerprint FingerprintOf(GooglePhotosPreparedFile file) =>
        !string.IsNullOrWhiteSpace(file.Sha256)
            ? new FileSourceFingerprint(file.Path, file.Size, file.Sha256)
            : FileSourceFingerprint.Compute(file.Path);
}
