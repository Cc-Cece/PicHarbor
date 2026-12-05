namespace PicHarbor.Core.Storage;

/// <summary>Portable logical library and physical member identities.</summary>
public sealed record LibraryIdentity(string LibraryId, string StorageId);

/// <summary>Device source identity kept separately from physical media locations.</summary>
public sealed record SourceIdentity(string DeviceId,string SourcePath,long Size,DateTimeOffset? ModifiedAt,string MediaId);

/// <summary>Availability of one physical copy.</summary>
public enum ReplicaState
{
    /// <summary>Accessible file.</summary>
    Available,
    /// <summary>Member is disconnected.</summary>
    Offline,
    /// <summary>Member cannot currently be accessed.</summary>
    Inaccessible,
    /// <summary>Accessible member no longer has the file.</summary>
    Missing,
    /// <summary>Content differs from its previous digest.</summary>
    Changed,
    /// <summary>Recoverable redundant copy.</summary>
    Recycled
}

/// <summary>A portable archive member.</summary>
public sealed record LibraryMember(string LibraryId, string StorageId, string Root, bool Included = true);

/// <summary>A media location preserving its own archive root.</summary>
public sealed record LibraryMedia(string MediaId, string StorageId, string Root, string RelativePath,
    long Size, string? Sha256, ReplicaState State, DateTimeOffset? CapturedAt = null)
{
    /// <summary>First successful archival time, distinct from the photo's capture date.</summary>
    public DateTimeOffset? ArchivedAt { get; init; }

    /// <summary>File size in bytes recorded on the last successful content verification.</summary>
    public long? VerifiedSize { get; init; }

    /// <summary>UTC last-write-time ticks recorded on the last successful content verification.</summary>
    public long? VerifiedMtimeTicks { get; init; }
}

/// <summary>Execution phase of an archive self-check.</summary>
public enum LibraryCheckPhase
{
    /// <summary>Checking file existence, verification stamps, and SHA-256 digests.</summary>
    Verifying,
    /// <summary>Re-verifying and recycling identical redundant copies.</summary>
    Recycling,
    /// <summary>Expiring aged recycled copies past retention.</summary>
    Purging,
}

/// <summary>Byte-weighted, phase-aware progress reported by <see cref="LibraryMaintenanceService"/>.</summary>
public sealed record LibraryCheckProgress(
    LibraryCheckPhase Phase,
    int ProcessedFiles,
    int TotalFiles,
    long ProcessedBytes,
    long TotalBytes)
{
    /// <summary>Progress percentage (0-100) weighted by bytes when available, else by file count.</summary>
    public int Percent => TotalBytes > 0
        ? (int)Math.Clamp(Math.Round(ProcessedBytes * 100.0 / TotalBytes), 0, 100)
        : (TotalFiles > 0 ? (int)Math.Clamp(Math.Round(ProcessedFiles * 100.0 / TotalFiles), 0, 100) : 0);
}

/// <summary>Outcomes of an archive self-check.</summary>
public sealed record LibraryCheckResult(int Checked, int Recycled, int Purged, IReadOnlyList<string> Errors);

/// <summary>A recoverable redundant copy with a stable operation identity.</summary>
public sealed record RecycledCopy(string Root, string OperationId, string RelativePath, DateTimeOffset RecycledAt);
