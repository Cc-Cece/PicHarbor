using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;

namespace PicHarbor.Server.Vault;

public sealed record UnlockLeaseInfo(
    string SessionId,
    DateTimeOffset GrantedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

/// <summary>
/// Tracks per-browser-session unlock durations independently.
/// When a session's lease expires, only that session becomes locked;
/// the physical archive is re-locked when the last active (non-expired) session lease ends.
/// </summary>
public sealed class UnlockSessionLeaseStore
{
    private readonly object sync = new();
    private readonly Dictionary<string, UnlockLeaseInfo> leases = new(StringComparer.Ordinal);
    private bool hadActiveLease;

    public UnlockLeaseInfo Grant(string sessionId, int durationMinutes, DateTimeOffset? nowUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        DateTimeOffset? expires = durationMinutes <= 0
            ? null
            : now.AddMinutes(Math.Clamp(durationMinutes, 1, 525600));

        var info = new UnlockLeaseInfo(sessionId, now, expires);
        lock (sync)
        {
            leases[sessionId] = info;
            hadActiveLease = true;
        }

        return info;
    }

    public bool IsSessionUnlocked(string? sessionId, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (sync)
        {
            if (!leases.TryGetValue(sessionId, out UnlockLeaseInfo? info))
            {
                return false;
            }

            if (info.ExpiresAtUtc is { } exp && exp <= now)
            {
                leases.Remove(sessionId);
                return false;
            }

            return true;
        }
    }

    public (bool Unlocked, int? RemainingSeconds, DateTimeOffset? ExpiresAtUtc) GetSessionState(
        string? sessionId,
        DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return (false, 0, null);
        }

        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (sync)
        {
            if (!leases.TryGetValue(sessionId, out UnlockLeaseInfo? info))
            {
                return (false, 0, null);
            }

            if (info.ExpiresAtUtc is null)
            {
                return (true, null, null);
            }

            TimeSpan left = info.ExpiresAtUtc.Value - now;
            if (left <= TimeSpan.Zero)
            {
                leases.Remove(sessionId);
                return (false, 0, null);
            }

            return (true, (int)Math.Ceiling(left.TotalSeconds), info.ExpiresAtUtc);
        }
    }

    /// <summary>
    /// Revokes one session's unlock lease. Returns <see langword="true"/> when no active leases remain
    /// (signaling the caller to physically lock the archive).
    /// </summary>
    public bool RevokeSession(string? sessionId, DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (sync)
        {
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                leases.Remove(sessionId);
            }

            RemoveExpiredLocked(now);
            if (leases.Count == 0)
            {
                hadActiveLease = false;
                return true;
            }

            return false;
        }
    }

    public void RevokeAll()
    {
        lock (sync)
        {
            leases.Clear();
            hadActiveLease = false;
        }
    }

    /// <summary>
    /// Prunes expired leases. Returns <see langword="true"/> if at least one lease was active previously
    /// and the last non-expired lease has now expired (so the physical archive must be re-locked).
    /// </summary>
    public bool PruneExpiredAndShouldPhysicalLock(DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (sync)
        {
            if (!hadActiveLease)
            {
                return false;
            }

            RemoveExpiredLocked(now);
            if (leases.Count == 0)
            {
                hadActiveLease = false;
                return true;
            }

            return false;
        }
    }

    public int ActiveCount(DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (sync)
        {
            RemoveExpiredLocked(now);
            return leases.Count;
        }
    }

    private void RemoveExpiredLocked(DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach ((string key, UnlockLeaseInfo info) in leases)
        {
            if (info.ExpiresAtUtc is { } exp && exp <= now)
            {
                expired ??= [];
                expired.Add(key);
            }
        }

        if (expired is not null)
        {
            foreach (string key in expired)
            {
                leases.Remove(key);
            }
        }
    }
}

/// <summary>
/// Periodically reaps expired per-session unlock leases and physically re-locks the archive
/// when the last active session lease ends.
/// </summary>
public sealed class VaultLeaseReaperService(
    UnlockSessionLeaseStore leaseStore,
    IVaultBridge vault,
    LibraryRootRegistry registry,
    TaskProgressHub hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                if (leaseStore.PruneExpiredAndShouldPhysicalLock())
                {
                    VaultBridgeStatus st = await vault.QueryStatusAsync(stoppingToken).ConfigureAwait(false);
                    if (st.HasPassword && st.IsUnlocked)
                    {
                        await vault.LockAsync(stoppingToken).ConfigureAwait(false);
                        registry.Refresh();
                        hub.Publish(new TaskProgressEvent(
                            Type: "vault.locked",
                            Timestamp: DateTimeOffset.UtcNow,
                            TaskId: "vault",
                            Kind: default,
                            State: ServerTaskState.Completed,
                            PlannedCount: 0,
                            CompletedCount: 0,
                            CopiedCount: 0,
                            SkippedCount: 0,
                            FailedCount: 0,
                            TotalBytes: 0,
                            BytesTransferred: 0,
                            CurrentItem: null,
                            ErrorCode: null,
                            ErrorMessage: null));
                    }
                }
            }
            catch when (!stoppingToken.IsCancellationRequested)
            {
                // Best-effort reaper; retry on next tick.
            }
        }
    }
}
