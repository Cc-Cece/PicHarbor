using System.Net;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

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
/// Manages the active server password hash: prefers an explicit env/config hash on startup,
/// falls back to <see cref="ServerSettingsStore"/> (<c>server-settings.json</c>),
/// and supports one-time local first-run setup and authenticated password changes.
/// </summary>
public sealed class ServerPasswordStore
{
    public const int MinimumPasswordLength = 8;
    public const string SettingsFileName = ServerSettingsStore.SettingsFileName;

    private readonly object sync = new();
    private readonly ServerSettingsStore settingsStore;
    private string currentHash;

    public ServerPasswordStore(ServerOptions options, ServerSettingsStore? settingsStore = null)
    {
        this.settingsStore = settingsStore ?? new ServerSettingsStore(options);

        if (PasswordHasher.IsValidFormat(options.PasswordHash))
        {
            currentHash = options.PasswordHash.Trim();
        }
        else
        {
            string? persisted = this.settingsStore.Snapshot().PasswordHash;
            currentHash = PasswordHasher.IsValidFormat(persisted) ? persisted!.Trim() : "";
        }
    }

    public string SettingsPath => settingsStore.SettingsPath;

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
            settingsStore.Update(s => s with { PasswordHash = hash });
            currentHash = hash;
            errorCode = null;
            return true;
        }
    }

    public bool TryChangePassword(string currentPassword, string newPassword, out string? errorCode)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinimumPasswordLength)
        {
            errorCode = "PASSWORD_TOO_SHORT";
            return false;
        }

        lock (sync)
        {
            if (!PasswordHasher.IsValidFormat(currentHash) || !PasswordHasher.Verify(currentPassword, currentHash))
            {
                errorCode = "AUTH_INVALID_CREDENTIALS";
                return false;
            }

            string hash = PasswordHasher.Hash(newPassword);
            settingsStore.Update(s => s with { PasswordHash = hash });
            currentHash = hash;
            errorCode = null;
            return true;
        }
    }
}
