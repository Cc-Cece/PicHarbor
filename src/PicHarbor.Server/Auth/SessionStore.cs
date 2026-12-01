using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace PicHarbor.Server.Auth;

public sealed record SessionInfo(string Token, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed class SessionStore
{
    public const string CookieName = "picharbor_session";

    private readonly ConcurrentDictionary<string, SessionInfo> sessions = new(StringComparer.Ordinal);
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan ttl;

    public SessionStore(TimeSpan ttl, TimeProvider? timeProvider = null)
    {
        this.ttl = ttl > TimeSpan.Zero ? ttl : TimeSpan.FromHours(24);
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public SessionInfo Create()
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        DateTimeOffset now = timeProvider.GetUtcNow();
        var session = new SessionInfo(token, now, now.Add(ttl));
        sessions[token] = session;
        return session;
    }

    public bool TryValidate(string? token, out SessionInfo? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(token) || !sessions.TryGetValue(token, out SessionInfo? found))
        {
            return false;
        }

        if (found.ExpiresAt <= timeProvider.GetUtcNow())
        {
            sessions.TryRemove(token, out _);
            return false;
        }

        session = found;
        return true;
    }

    public void Revoke(string? token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            sessions.TryRemove(token, out _);
        }
    }
}
