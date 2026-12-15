using System.Security.Cryptography;
using System.Text;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Auth;

public sealed record GeneratedApiToken(
    string Id,
    string Name,
    string PlaintextToken,
    string Prefix,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Manages bearer API tokens stored as SHA-256 hashes only in <see cref="ServerSettingsStore"/>.
/// Plaintext tokens are returned once at creation time and never persisted.
/// </summary>
public sealed class ApiTokenService(ServerSettingsStore settingsStore)
{
    public const string TokenPrefix = "ph_tok_";
    public const string HeaderName = "X-PicHarbor-Token";

    public GeneratedApiToken CreateToken(string name)
    {
        string trimmedName = string.IsNullOrWhiteSpace(name) ? "API Token" : name.Trim();
        byte[] randomBytes = RandomNumberGenerator.GetBytes(32);
        string rawSecret = Convert.ToBase64String(randomBytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
        string plaintext = $"{TokenPrefix}{rawSecret}";
        string hash = ComputeSha256Hex(plaintext);
        string id = Guid.NewGuid().ToString("N")[..12];
        string prefix = plaintext[..Math.Min(14, plaintext.Length)];
        DateTimeOffset now = DateTimeOffset.UtcNow;

        var record = new PersistedApiToken(id, trimmedName, hash, prefix, now, null);
        settingsStore.UpdateServerOnly(s =>
        {
            List<PersistedApiToken> list = s.ApiTokens is null ? [] : new List<PersistedApiToken>(s.ApiTokens);
            list.Add(record);
            return s with { ApiTokens = list };
        });

        return new GeneratedApiToken(id, trimmedName, plaintext, prefix, now);
    }

    public IReadOnlyList<PersistedApiToken> ListTokens()
    {
        ServerOnlySettings s = settingsStore.Snapshot().ServerOnly ?? new ServerOnlySettings();
        return s.ApiTokens ?? [];
    }

    public bool RevokeToken(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        bool removed = false;
        settingsStore.UpdateServerOnly(s =>
        {
            if (s.ApiTokens is null || s.ApiTokens.Count == 0)
            {
                return s;
            }

            List<PersistedApiToken> next = s.ApiTokens
                .Where(t => !string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            removed = next.Count != s.ApiTokens.Count;
            return removed ? s with { ApiTokens = next } : s;
        });

        return removed;
    }

    public bool TryValidate(string? rawToken, out PersistedApiToken? matched)
    {
        matched = null;
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return false;
        }

        string candidateHash = ComputeSha256Hex(rawToken.Trim());
        byte[] candidateBytes = Encoding.ASCII.GetBytes(candidateHash);
        IReadOnlyList<PersistedApiToken> tokens = ListTokens();
        foreach (PersistedApiToken tok in tokens)
        {
            byte[] storedBytes = Encoding.ASCII.GetBytes(tok.TokenHash);
            if (storedBytes.Length == candidateBytes.Length
                && CryptographicOperations.FixedTimeEquals(storedBytes, candidateBytes))
            {
                matched = tok;
                DateTimeOffset now = DateTimeOffset.UtcNow;
                string matchedId = tok.Id;
                settingsStore.UpdateServerOnly(s =>
                {
                    if (s.ApiTokens is null) return s;
                    List<PersistedApiToken> updated = s.ApiTokens
                        .Select(t => string.Equals(t.Id, matchedId, StringComparison.OrdinalIgnoreCase)
                            ? t with { LastUsedAtUtc = now }
                            : t)
                        .ToList();
                    return s with { ApiTokens = updated };
                });
                return true;
            }
        }

        return false;
    }

    public static string ComputeSha256Hex(string input)
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }
}
