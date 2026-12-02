using System.Text;
using System.Text.Json;
using PicHarbor.Core.Platform;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Storage;

public sealed record ConfiguredStorageRoot(string Id, string Name, string Path);

public sealed record ServerPreferences(
    string OrganizeScheme = "month",
    bool GroupMediaByDevice = true,
    bool RebackupDeletedPhotos = true,
    string VerificationMode = "normal",
    bool AutoCompleteLivePair = true,
    bool AutoCompleteAaeSidecar = true,
    bool AutoCompleteRawJpg = false,
    int GooglePhotosThreads = 3,
    int GooglePhotosTimeoutSeconds = 60,
    int GooglePhotosAutoRetryAttempts = 3,
    string GooglePhotosQuality = "unlimited",
    bool GooglePhotosSkipExistingFilenames = false,
    string GooglePhotosLiveStrategy = "applePair",
    string GooglePhotosLoginMethod = "browser",
    string AndroidFtpHost = "",
    int AndroidFtpPort = 2121,
    string AndroidFtpUser = "anonymous",
    string? AndroidFtpPasswordProtected = null);

public sealed record PersistedServerSettings(
    string? PasswordHash = null,
    string? PrimaryRootId = null,
    List<ConfiguredStorageRoot>? ConfiguredRoots = null,
    string? GooglePhotosProxy = null,
    ServerPreferences? Preferences = null);

/// <summary>
/// Thread-safe, atomically-persisted JSON store for server-local settings (<c>server-settings.json</c>)
/// under <see cref="ServerOptions.ResolveDataDir"/>.
/// </summary>
public sealed class ServerSettingsStore
{
    public const string SettingsFileName = "server-settings.json";
    private const string ProtectedPrefix = "protected:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object sync = new();
    private readonly string settingsPath;
    private PersistedServerSettings current;

    public ServerSettingsStore(ServerOptions options)
    {
        settingsPath = Path.Combine(options.ResolveDataDir(), SettingsFileName);
        current = LoadOrDefault(settingsPath);
    }

    public string SettingsPath => settingsPath;

    public PersistedServerSettings Snapshot()
    {
        lock (sync)
        {
            return current with
            {
                ConfiguredRoots = current.ConfiguredRoots is null
                    ? []
                    : new List<ConfiguredStorageRoot>(current.ConfiguredRoots),
                Preferences = current.Preferences ?? new ServerPreferences()
            };
        }
    }

    public PersistedServerSettings Update(Func<PersistedServerSettings, PersistedServerSettings> transform)
    {
        lock (sync)
        {
            PersistedServerSettings updated = transform(current);
            PersistAtomically(settingsPath, updated);
            current = updated;
            return updated;
        }
    }

    public string GetAndroidFtpPassword()
    {
        string? stored = Snapshot().Preferences?.AndroidFtpPasswordProtected;
        return UnprotectSecret(stored);
    }

    public static string? ProtectSecret(string? plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            return null;
        }

        byte[] protectedBytes = PlatformServices.DataProtector.Protect(Encoding.UTF8.GetBytes(plain));
        return ProtectedPrefix + Convert.ToBase64String(protectedBytes);
    }

    public static string UnprotectSecret(string? stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith(ProtectedPrefix, StringComparison.Ordinal))
        {
            return "";
        }

        try
        {
            byte[] protectedBytes = Convert.FromBase64String(stored[ProtectedPrefix.Length..]);
            byte[] plainBytes = PlatformServices.DataProtector.Unprotect(protectedBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch
        {
            return "";
        }
    }

    private static PersistedServerSettings LoadOrDefault(string path)
    {
        if (!File.Exists(path))
        {
            return new PersistedServerSettings(ConfiguredRoots: [], Preferences: new ServerPreferences());
        }

        try
        {
            string json = File.ReadAllText(path);
            PersistedServerSettings? loaded = JsonSerializer.Deserialize<PersistedServerSettings>(json, JsonOptions);
            return loaded is null
                ? new PersistedServerSettings(ConfiguredRoots: [], Preferences: new ServerPreferences())
                : loaded with
                {
                    ConfiguredRoots = loaded.ConfiguredRoots ?? [],
                    Preferences = loaded.Preferences ?? new ServerPreferences()
                };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PersistedServerSettings(ConfiguredRoots: [], Preferences: new ServerPreferences());
        }
    }

    private static void PersistAtomically(string path, PersistedServerSettings settings)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        PlatformServices.SecureDirectory.RestrictToCurrentUser(dir);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(tempPath, path, overwrite: true);
    }
}
