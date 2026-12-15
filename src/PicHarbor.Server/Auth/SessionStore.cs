using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PicHarbor.Server.Auth;

public sealed record SessionInfo(string Token, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed class SessionStore
{
    public const string CookieName = "picharbor_session";
    public const string FileName = "sessions.json";

    private sealed record PersistedSession(string TokenHash, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
    private sealed record PersistedSessionFile(List<PersistedSession> Sessions);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly ConcurrentDictionary<string, PersistedSession> sessionsByHash = new(StringComparer.Ordinal);
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan ttl;
    private readonly string? persistencePath;
    private readonly object fileGate = new();

    public SessionStore(TimeSpan ttl, TimeProvider? timeProvider = null, string? persistencePath = null)
    {
        this.ttl = ttl > TimeSpan.Zero ? ttl : TimeSpan.FromHours(24);
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.persistencePath = string.IsNullOrWhiteSpace(persistencePath) ? null : Path.GetFullPath(persistencePath);
        LoadFromDisk();
    }

    public SessionInfo Create()
    {
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        string hash = HashToken(token);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expires = now.Add(ttl);
        sessionsByHash[hash] = new PersistedSession(hash, now, expires);
        PruneAndSave();
        return new SessionInfo(token, now, expires);
    }

    public bool TryValidate(string? token, out SessionInfo? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        string hash = HashToken(token);
        if (!sessionsByHash.TryGetValue(hash, out PersistedSession? found))
        {
            return false;
        }

        if (found.ExpiresAt <= timeProvider.GetUtcNow())
        {
            sessionsByHash.TryRemove(hash, out _);
            PruneAndSave();
            return false;
        }

        session = new SessionInfo(token, found.CreatedAt, found.ExpiresAt);
        return true;
    }

    public void Revoke(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        if (sessionsByHash.TryRemove(HashToken(token), out _))
        {
            PruneAndSave();
        }
    }

    public void RevokeAll()
    {
        sessionsByHash.Clear();
        PruneAndSave();
    }

    public void RevokeAllExcept(string? keepToken)
    {
        string? keepHash = string.IsNullOrWhiteSpace(keepToken) ? null : HashToken(keepToken);
        bool changed = false;
        foreach (string hash in sessionsByHash.Keys)
        {
            if (keepHash is null || !string.Equals(hash, keepHash, StringComparison.Ordinal))
            {
                if (sessionsByHash.TryRemove(hash, out _))
                {
                    changed = true;
                }
            }
        }

        if (changed)
        {
            PruneAndSave();
        }
    }

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private void LoadFromDisk()
    {
        if (persistencePath is null || !File.Exists(persistencePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(persistencePath);
            PersistedSessionFile? loaded = JsonSerializer.Deserialize<PersistedSessionFile>(json, JsonOptions);
            if (loaded?.Sessions is null)
            {
                return;
            }

            DateTimeOffset now = timeProvider.GetUtcNow();
            bool pruned = false;
            foreach (PersistedSession entry in loaded.Sessions)
            {
                if (string.IsNullOrWhiteSpace(entry.TokenHash) || entry.ExpiresAt <= now)
                {
                    pruned = true;
                    continue;
                }
                sessionsByHash[entry.TokenHash] = entry;
            }

            if (pruned)
            {
                PruneAndSave();
            }
        }
        catch
        {
            // Corrupted session file: start with empty session set.
        }
    }

    private void PruneAndSave()
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        foreach (KeyValuePair<string, PersistedSession> kv in sessionsByHash)
        {
            if (kv.Value.ExpiresAt <= now)
            {
                sessionsByHash.TryRemove(kv.Key, out _);
            }
        }

        if (persistencePath is null)
        {
            return;
        }

        lock (fileGate)
        {
            try
            {
                string? dir = Path.GetDirectoryName(persistencePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var payload = new PersistedSessionFile(sessionsByHash.Values.ToList());
                string json = JsonSerializer.Serialize(payload, JsonOptions);
                string tmp = persistencePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                File.Move(tmp, persistencePath, overwrite: true);
            }
            catch
            {
                // Best-effort persistence; in-memory state stays valid.
            }
        }
    }
}
