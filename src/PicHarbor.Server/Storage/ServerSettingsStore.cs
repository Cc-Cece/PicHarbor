using System.Text;
using System.Text.Json;
using PicHarbor.Core.Platform;
using PicHarbor.Core.Storage;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Storage;

public sealed record ConfiguredStorageRoot(string Id, string Name, string Path);

public sealed record ServerPreferences(
    string OrganizeScheme = "month",
    bool GroupMediaByDevice = true,
    bool RebackupDeletedPhotos = true,
    string VerificationMode = "normal",
    bool WirelessReceiveEnabled = true,
    bool AutoCompleteLivePair = true,
    bool AutoCompleteAaeSidecar = true,
    bool AutoCompleteRawJpg = false,
    bool SyncExifToLastWriteTime = true,
    bool SyncExifToCreationTime = false,
    int GooglePhotosThreads = 3,
    int GooglePhotosTimeoutSeconds = 60,
    int GooglePhotosAutoRetryAttempts = 3,
    string GooglePhotosQuality = "unlimited",
    bool GooglePhotosSkipExistingFilenames = false,
    string GooglePhotosLiveStrategy = "automatic",
    int ReadTimeoutSeconds = 30,
    bool PreventSleepDuringTransfer = true,
    string AndroidFtpHost = "",
    int AndroidFtpPort = 2121,
    string AndroidFtpUser = "anonymous",
    string? AndroidFtpPasswordProtected = null,
    int VaultIdleTimeoutMinutes = 0);

public sealed record PersistedApiToken(
    string Id,
    string Name,
    string TokenHash,
    string Prefix,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastUsedAtUtc = null);

public sealed record ServerOnlySettings(
    int DefaultUnlockDurationMinutes = 30,
    Dictionary<string, bool>? AutoBackupEnabledByDevice = null,
    bool ScheduledGoogleSyncEnabled = false,
    string ScheduledGoogleSyncMode = "daily",
    string ScheduledGoogleSyncDailyTime = "02:00",
    int ScheduledGoogleSyncIntervalHours = 24,
    bool WatchFolderEnabled = false,
    string WatchFolderPath = "",
    string WatchFolderSubdirMode = "flatten",
    string WatchFolderSourcePolicy = "delete",
    bool AutostartEnabled = false,
    List<PersistedApiToken>? ApiTokens = null,
    string? SkippedUpdateVersion = null,
    int? ListenPort = null,
    string? BindMode = null,
    bool? SetupCompleted = null,
    string? LaunchMode = null,
    bool AppWindowHintShown = false,
    bool AppWindowFallbackHintShown = false);

public sealed record PersistedServerSettings(
    string? PasswordHash = null,
    string? PrimaryRootId = null,
    List<ConfiguredStorageRoot>? ConfiguredRoots = null,
    string? GooglePhotosProxy = null,
    ServerPreferences? Preferences = null,
    ServerOnlySettings? ServerOnly = null);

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
    private readonly SharedPreferencesStore sharedStore;
    private PersistedServerSettings current;

    public ServerSettingsStore(ServerOptions options)
    {
        settingsPath = Path.Combine(options.ResolveDataDir(), SettingsFileName);
        // Use isolated preferences.json inside DataDir when tests explicitly override DataDir;
        // in production, share %APPDATA%\PicHarbor\preferences.json with WPF.
        string? customSharedPath = !string.IsNullOrWhiteSpace(options.DataDir)
            ? Path.Combine(options.ResolveDataDir(), SharedPreferencesStore.FileName)
            : null;
        sharedStore = new SharedPreferencesStore(
            filePath: customSharedPath,
            legacyWpfConfigPath: customSharedPath is null ? null : "",
            legacyServerSettingsPath: settingsPath);
        current = LoadOrDefault(settingsPath);
    }

    public string SettingsPath => settingsPath;

    public PersistedServerSettings Snapshot()
    {
        lock (sync)
        {
            SharedPreferences shared = sharedStore.Load();
            ServerPreferences basePrefs = current.Preferences ?? new ServerPreferences();
            ServerPreferences mergedPrefs = basePrefs with
            {
                OrganizeScheme = shared.OrganizeScheme,
                GroupMediaByDevice = shared.GroupMediaByDevice,
                RebackupDeletedPhotos = shared.RebackupDeletedPhotos,
                VerificationMode = shared.VerificationMode,
                WirelessReceiveEnabled = shared.WirelessReceiveEnabled,
                AutoCompleteLivePair = shared.AutoCompleteLivePair,
                AutoCompleteAaeSidecar = shared.AutoCompleteAaeSidecar,
                AutoCompleteRawJpg = shared.AutoCompleteRawJpg,
                SyncExifToLastWriteTime = shared.SyncExifToLastWriteTime,
                SyncExifToCreationTime = shared.SyncExifToCreationTime,
                GooglePhotosThreads = shared.GooglePhotosThreads,
                GooglePhotosTimeoutSeconds = shared.GooglePhotosTimeoutSeconds,
                GooglePhotosAutoRetryAttempts = shared.GooglePhotosAutoRetryAttempts,
                GooglePhotosQuality = shared.GooglePhotosQuality,
                GooglePhotosSkipExistingFilenames = shared.GooglePhotosSkipExistingFilenames,
                GooglePhotosLiveStrategy = shared.GooglePhotosLiveStrategy,
                ReadTimeoutSeconds = shared.ReadTimeoutSeconds,
                PreventSleepDuringTransfer = shared.PreventSleepDuringTransfer,
                AndroidFtpHost = shared.AndroidFtpHost,
                AndroidFtpPort = shared.AndroidFtpPort,
                AndroidFtpUser = shared.AndroidFtpUser,
                VaultIdleTimeoutMinutes = shared.IdleLockMinutes
            };

            return current with
            {
                GooglePhotosProxy = string.IsNullOrWhiteSpace(shared.GooglePhotosProxy) ? current.GooglePhotosProxy : shared.GooglePhotosProxy,
                ConfiguredRoots = current.ConfiguredRoots is null
                    ? []
                    : new List<ConfiguredStorageRoot>(current.ConfiguredRoots),
                Preferences = mergedPrefs,
                ServerOnly = CloneServerOnly(current.ServerOnly)
            };
        }
    }

    public PersistedServerSettings Update(Func<PersistedServerSettings, PersistedServerSettings> transform)
    {
        lock (sync)
        {
            PersistedServerSettings seeded = Snapshot();
            PersistedServerSettings updated = transform(seeded);
            PersistAtomically(settingsPath, updated);
            current = updated;

            ServerPreferences p = updated.Preferences ?? new ServerPreferences();
            sharedStore.Update(_ => new SharedPreferences(
                OrganizeScheme: p.OrganizeScheme,
                GroupMediaByDevice: p.GroupMediaByDevice,
                RebackupDeletedPhotos: p.RebackupDeletedPhotos,
                VerificationMode: p.VerificationMode,
                WirelessReceiveEnabled: p.WirelessReceiveEnabled,
                AutoCompleteLivePair: p.AutoCompleteLivePair,
                AutoCompleteAaeSidecar: p.AutoCompleteAaeSidecar,
                AutoCompleteRawJpg: p.AutoCompleteRawJpg,
                SyncExifToLastWriteTime: p.SyncExifToLastWriteTime,
                SyncExifToCreationTime: p.SyncExifToCreationTime,
                GooglePhotosProxy: updated.GooglePhotosProxy ?? "",
                GooglePhotosThreads: p.GooglePhotosThreads,
                GooglePhotosTimeoutSeconds: p.GooglePhotosTimeoutSeconds,
                GooglePhotosAutoRetryAttempts: p.GooglePhotosAutoRetryAttempts,
                GooglePhotosQuality: p.GooglePhotosQuality,
                GooglePhotosSkipExistingFilenames: p.GooglePhotosSkipExistingFilenames,
                GooglePhotosLiveStrategy: p.GooglePhotosLiveStrategy,
                ReadTimeoutSeconds: p.ReadTimeoutSeconds,
                PreventSleepDuringTransfer: p.PreventSleepDuringTransfer,
                IdleLockMinutes: p.VaultIdleTimeoutMinutes,
                AndroidFtpHost: p.AndroidFtpHost,
                AndroidFtpPort: p.AndroidFtpPort,
                AndroidFtpUser: p.AndroidFtpUser));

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

    public ServerOnlySettings UpdateServerOnly(Func<ServerOnlySettings, ServerOnlySettings> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        lock (sync)
        {
            ServerOnlySettings baseSettings = CloneServerOnly(current.ServerOnly);
            ServerOnlySettings updated = mutator(baseSettings);
            current = current with { ServerOnly = updated };
            PersistAtomically(settingsPath, current);
            return CloneServerOnly(updated);
        }
    }

    private static ServerOnlySettings CloneServerOnly(ServerOnlySettings? s)
    {
        if (s is null)
        {
            return new ServerOnlySettings(
                AutoBackupEnabledByDevice: new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                ApiTokens: []);
        }

        return s with
        {
            AutoBackupEnabledByDevice = s.AutoBackupEnabledByDevice is null
                ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(s.AutoBackupEnabledByDevice, StringComparer.OrdinalIgnoreCase),
            ApiTokens = s.ApiTokens is null ? [] : new List<PersistedApiToken>(s.ApiTokens)
        };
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
