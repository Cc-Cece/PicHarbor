using System.Net;
using System.Text.Json;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Auth;

/// <summary>
/// Checks whether an incoming HTTP request originated from a loopback interface.
/// </summary>
public interface ISetupOriginChecker
{
    bool IsLoopback(HttpContext context);
}

public sealed class DefaultSetupOriginChecker : ISetupOriginChecker
{
    public bool IsLoopback(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
}

/// <summary>
/// Manages the active server password hash: prefers an explicit env/config hash,
/// falls back to an atomically persisted <c>server-settings.json</c> under <see cref="ServerOptions.ResolveDataDir"/>,
/// and supports one-time local first-run setup when neither is present.
/// </summary>
public sealed class ServerPasswordStore
{
    public const int MinimumPasswordLength = 8;
    public const string SettingsFileName = "server-settings.json";

    private sealed record PersistedServerSettings(string PasswordHash);

    private readonly object sync = new();
    private readonly string settingsPath;
    private string currentHash;

    public ServerPasswordStore(ServerOptions options)
    {
        settingsPath = Path.Combine(options.ResolveDataDir(), SettingsFileName);

        if (PasswordHasher.IsValidFormat(options.PasswordHash))
        {
            currentHash = options.PasswordHash.Trim();
        }
        else
        {
            currentHash = TryLoadPersistedHash(settingsPath) ?? "";
        }
    }

    public string SettingsPath => settingsPath;

    public string CurrentHash
    {
        get
        {
            lock (sync)
            {
                return currentHash;
            }
        }
    }

    public bool IsSetupRequired => !PasswordHasher.IsValidFormat(CurrentHash);

    public bool TryCompleteSetup(string password, out string? errorCode)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength)
        {
            errorCode = "PASSWORD_TOO_SHORT";
            return false;
        }

        lock (sync)
        {
            if (PasswordHasher.IsValidFormat(currentHash))
            {
                errorCode = "AUTH_ALREADY_CONFIGURED";
                return false;
            }

            string hash = PasswordHasher.Hash(password);
            PersistHashAtomically(settingsPath, hash);
            currentHash = hash;
            errorCode = null;
            return true;
        }
    }

    private static string? TryLoadPersistedHash(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path);
            PersistedServerSettings? settings = JsonSerializer.Deserialize<PersistedServerSettings>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            return PasswordHasher.IsValidFormat(settings?.PasswordHash)
                ? settings!.PasswordHash.Trim()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void PersistHashAtomically(string path, string hash)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string json = JsonSerializer.Serialize(
            new PersistedServerSettings(hash),
            new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
