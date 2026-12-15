#pragma warning disable CS1591
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicHarbor.Core.Storage;

/// <summary>
/// Unified user preferences shared between WPF (<c>PicHarbor.Gui</c>) and Web/Server (<c>PicHarbor.Server</c>).
/// Persisted atomically to <c>%APPDATA%\PicHarbor\preferences.json</c> (or platform AppData equivalent).
/// </summary>
public sealed record SharedPreferences(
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
    string GooglePhotosProxy = "",
    int GooglePhotosThreads = 3,
    int GooglePhotosTimeoutSeconds = 60,
    int GooglePhotosAutoRetryAttempts = 3,
    string GooglePhotosQuality = "unlimited",
    bool GooglePhotosSkipExistingFilenames = false,
    string GooglePhotosLiveStrategy = "automatic",
    int ReadTimeoutSeconds = 30,
    bool PreventSleepDuringTransfer = true,
    int IdleLockMinutes = 0,
    string AndroidFtpHost = "",
    int AndroidFtpPort = 2121,
    string AndroidFtpUser = "anonymous");

/// <summary>
/// Cross-process atomic store for <see cref="SharedPreferences"/> with lossless first-run migration
/// from legacy WPF <c>config.json</c> and Server <c>server-settings.json</c>.
/// </summary>
public sealed class SharedPreferencesStore
{
    public const string FileName = "preferences.json";
    private const string MutexName = "Local\\PicHarbor.SharedPreferences.v1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string filePath;
    private readonly string? legacyWpfConfigPath;
    private readonly string? legacyServerSettingsPath;
    private readonly object gate = new();

    public SharedPreferencesStore(
        string? filePath = null,
        string? legacyWpfConfigPath = null,
        string? legacyServerSettingsPath = null)
    {
        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PicHarbor");
        this.filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(defaultDir, FileName)
            : filePath;
        this.legacyWpfConfigPath = legacyWpfConfigPath ?? Path.Combine(defaultDir, "config.json");
        this.legacyServerSettingsPath = legacyServerSettingsPath;
    }

    public string FilePath => filePath;

    public SharedPreferences Load()
    {
        lock (gate)
        {
            return WithCrossProcessLock(() =>
            {
                if (File.Exists(filePath))
                {
                    return ReadFromFile(filePath) ?? new SharedPreferences();
                }

                SharedPreferences migrated = MigrateFromLegacyFiles();
                WriteAtomically(migrated);
                return migrated;
            });
        }
    }

    public SharedPreferences Update(Func<SharedPreferences, SharedPreferences> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        lock (gate)
        {
            return WithCrossProcessLock(() =>
            {
                SharedPreferences current = File.Exists(filePath)
                    ? (ReadFromFile(filePath) ?? new SharedPreferences())
                    : MigrateFromLegacyFiles();
                SharedPreferences next = Normalize(transform(current));
                WriteAtomically(next);
                return next;
            });
        }
    }

    public void Save(SharedPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        Update(_ => preferences);
    }

    private SharedPreferences MigrateFromLegacyFiles()
    {
        bool hasWpf = !string.IsNullOrWhiteSpace(legacyWpfConfigPath) && File.Exists(legacyWpfConfigPath);
        bool hasSrv = !string.IsNullOrWhiteSpace(legacyServerSettingsPath) && File.Exists(legacyServerSettingsPath);

        if (!hasWpf && !hasSrv)
        {
            return new SharedPreferences();
        }

        if (hasWpf && !hasSrv)
        {
            return Normalize(ReadFromLegacyWpf(legacyWpfConfigPath!));
        }

        if (!hasWpf && hasSrv)
        {
            return Normalize(ReadFromLegacyServer(legacyServerSettingsPath!));
        }

        DateTime wpfTime = File.GetLastWriteTimeUtc(legacyWpfConfigPath!);
        DateTime srvTime = File.GetLastWriteTimeUtc(legacyServerSettingsPath!);
        SharedPreferences wpf = ReadFromLegacyWpf(legacyWpfConfigPath!);
        SharedPreferences srv = ReadFromLegacyServer(legacyServerSettingsPath!);

        // Newer file wins on conflicts; non-empty strings fill empty defaults.
        SharedPreferences primary = srvTime > wpfTime ? srv : wpf;
        SharedPreferences secondary = srvTime > wpfTime ? wpf : srv;
        return Normalize(primary with
        {
            GooglePhotosProxy = !string.IsNullOrWhiteSpace(primary.GooglePhotosProxy)
                ? primary.GooglePhotosProxy
                : secondary.GooglePhotosProxy,
            AndroidFtpHost = !string.IsNullOrWhiteSpace(primary.AndroidFtpHost)
                ? primary.AndroidFtpHost
                : secondary.AndroidFtpHost
        });
    }

    private static SharedPreferences ReadFromLegacyWpf(string path)
    {
        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
            if (root is not JsonObject obj) return new SharedPreferences();

            string rawScheme = obj["SelectedScheme"]?.GetValue<string>() ?? "month";
            string scheme = NormalizeSchemeToken(rawScheme);

            bool strict = obj["StrictBackupVerification"]?.GetValue<bool>() ?? false;
            bool fast = obj["FastBackupVerification"]?.GetValue<bool>() ?? false;
            string verifyMode = strict ? "strict" : fast ? "fast" : "normal";

            bool unlimited = obj["GooglePhotosUnlimitedQuality"]?.GetValue<bool>() ?? true;
            bool saver = obj["GooglePhotosStorageSaver"]?.GetValue<bool>() ?? false;
            string quality = unlimited ? "unlimited" : saver ? "storageSaver" : "original";

            return new SharedPreferences(
                OrganizeScheme: scheme,
                GroupMediaByDevice: obj["GroupMediaByDevice"]?.GetValue<bool>() ?? true,
                RebackupDeletedPhotos: obj["RebackupDeletedPhotos"]?.GetValue<bool>() ?? true,
                VerificationMode: verifyMode,
                WirelessReceiveEnabled: obj["WirelessReceiveEnabled"]?.GetValue<bool>() ?? true,
                AutoCompleteLivePair: obj["AutoCompleteLivePhotoPair"]?.GetValue<bool>() ?? true,
                AutoCompleteAaeSidecar: obj["AutoCompleteAaeSidecar"]?.GetValue<bool>() ?? true,
                AutoCompleteRawJpg: obj["AutoCompleteRawJpg"]?.GetValue<bool>() ?? false,
                SyncExifToLastWriteTime: obj["SyncExifToLastWriteTime"]?.GetValue<bool>() ?? true,
                SyncExifToCreationTime: obj["SyncExifToCreationTime"]?.GetValue<bool>() ?? false,
                GooglePhotosProxy: obj["GooglePhotosProxy"]?.GetValue<string>() ?? "",
                GooglePhotosThreads: obj["GooglePhotosThreads"]?.GetValue<int>() ?? 3,
                GooglePhotosTimeoutSeconds: obj["GooglePhotosTimeoutSeconds"]?.GetValue<int>() ?? 60,
                GooglePhotosAutoRetryAttempts: obj["GooglePhotosAutoRetryAttempts"]?.GetValue<int>() ?? 3,
                GooglePhotosQuality: quality,
                GooglePhotosSkipExistingFilenames: obj["GooglePhotosSkipExistingFilenames"]?.GetValue<bool>() ?? false,
                GooglePhotosLiveStrategy: obj["GooglePhotosLiveStrategy"]?.GetValue<string>() ?? "automatic",
                ReadTimeoutSeconds: obj["ReadTimeoutSeconds"]?.GetValue<int>() ?? 30,
                PreventSleepDuringTransfer: obj["PreventSleepDuringTransfer"]?.GetValue<bool>() ?? true,
                IdleLockMinutes: obj["IdleLockMinutes"]?.GetValue<int>() ?? 0,
                AndroidFtpHost: obj["AndroidBackupFtpHost"]?.GetValue<string>() ?? obj["AndroidFtpHost"]?.GetValue<string>() ?? "",
                AndroidFtpPort: obj["AndroidBackupFtpPort"]?.GetValue<int>() ?? obj["AndroidFtpPort"]?.GetValue<int>() ?? 2121,
                AndroidFtpUser: obj["AndroidBackupFtpUser"]?.GetValue<string>() ?? obj["AndroidFtpUser"]?.GetValue<string>() ?? "anonymous");
        }
        catch
        {
            return new SharedPreferences();
        }
    }

    private static SharedPreferences ReadFromLegacyServer(string path)
    {
        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
            if (root is not JsonObject obj) return new SharedPreferences();
            JsonObject? p = obj["preferences"] as JsonObject ?? obj["Preferences"] as JsonObject;
            string proxy = obj["googlePhotosProxy"]?.GetValue<string>()
                ?? obj["GooglePhotosProxy"]?.GetValue<string>()
                ?? "";
            if (p is null) return new SharedPreferences(GooglePhotosProxy: proxy);

            return new SharedPreferences(
                OrganizeScheme: NormalizeSchemeToken(p["organizeScheme"]?.GetValue<string>() ?? "month"),
                GroupMediaByDevice: p["groupMediaByDevice"]?.GetValue<bool>() ?? true,
                RebackupDeletedPhotos: p["rebackupDeletedPhotos"]?.GetValue<bool>() ?? true,
                VerificationMode: p["verificationMode"]?.GetValue<string>() ?? "normal",
                WirelessReceiveEnabled: p["wirelessReceiveEnabled"]?.GetValue<bool>() ?? true,
                AutoCompleteLivePair: p["autoCompleteLivePair"]?.GetValue<bool>() ?? true,
                AutoCompleteAaeSidecar: p["autoCompleteAaeSidecar"]?.GetValue<bool>() ?? true,
                AutoCompleteRawJpg: p["autoCompleteRawJpg"]?.GetValue<bool>() ?? false,
                SyncExifToLastWriteTime: p["syncExifToLastWriteTime"]?.GetValue<bool>() ?? true,
                SyncExifToCreationTime: p["syncExifToCreationTime"]?.GetValue<bool>() ?? false,
                GooglePhotosProxy: proxy,
                GooglePhotosThreads: p["googlePhotosThreads"]?.GetValue<int>() ?? 3,
                GooglePhotosTimeoutSeconds: p["googlePhotosTimeoutSeconds"]?.GetValue<int>() ?? 60,
                GooglePhotosAutoRetryAttempts: p["googlePhotosAutoRetryAttempts"]?.GetValue<int>() ?? 3,
                GooglePhotosQuality: p["googlePhotosQuality"]?.GetValue<string>() ?? "unlimited",
                GooglePhotosSkipExistingFilenames: p["googlePhotosSkipExistingFilenames"]?.GetValue<bool>() ?? false,
                GooglePhotosLiveStrategy: p["googlePhotosLiveStrategy"]?.GetValue<string>() ?? "automatic",
                ReadTimeoutSeconds: p["readTimeoutSeconds"]?.GetValue<int>() ?? 30,
                PreventSleepDuringTransfer: p["preventSleepDuringTransfer"]?.GetValue<bool>() ?? true,
                IdleLockMinutes: p["vaultIdleTimeoutMinutes"]?.GetValue<int>() ?? p["idleLockMinutes"]?.GetValue<int>() ?? 0,
                AndroidFtpHost: p["androidFtpHost"]?.GetValue<string>() ?? "",
                AndroidFtpPort: p["androidFtpPort"]?.GetValue<int>() ?? 2121,
                AndroidFtpUser: p["androidFtpUser"]?.GetValue<string>() ?? "anonymous");
        }
        catch
        {
            return new SharedPreferences();
        }
    }

    public static string NormalizeSchemeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "month";
        string lower = raw.Trim().ToLowerInvariant();
        if (lower.StartsWith("year-month")) return "year-month";
        if (lower.StartsWith("year")) return "year";
        if (lower.StartsWith("day")) return "day";
        if (lower.StartsWith("flat")) return "flat";
        return "month";
    }

    private static SharedPreferences Normalize(SharedPreferences p) => p with
    {
        OrganizeScheme = NormalizeSchemeToken(p.OrganizeScheme),
        VerificationMode = p.VerificationMode?.Trim().ToLowerInvariant() is "fast" or "strict" ? p.VerificationMode.Trim().ToLowerInvariant() : "normal",
        GooglePhotosThreads = Math.Clamp(p.GooglePhotosThreads, 1, 6),
        GooglePhotosTimeoutSeconds = Math.Clamp(p.GooglePhotosTimeoutSeconds, 30, 120),
        GooglePhotosAutoRetryAttempts = Math.Clamp(p.GooglePhotosAutoRetryAttempts, 1, 5),
        ReadTimeoutSeconds = Math.Clamp(p.ReadTimeoutSeconds, 10, 120),
        IdleLockMinutes = Math.Clamp(p.IdleLockMinutes, 0, 1440),
        AndroidFtpPort = Math.Clamp(p.AndroidFtpPort, 1, 65535)
    };

    private static SharedPreferences? ReadFromFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            SharedPreferences? parsed = JsonSerializer.Deserialize<SharedPreferences>(json, JsonOptions);
            return parsed is null ? null : Normalize(parsed);
        }
        catch
        {
            return null;
        }
    }

    private void WriteAtomically(SharedPreferences value)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(tmp, filePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static T WithCrossProcessLock<T>(Func<T> action)
    {
        Mutex? mutex = null;
        bool acquired = false;
        try
        {
            mutex = new Mutex(false, MutexName);
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            return action();
        }
        catch
        {
            return action();
        }
        finally
        {
            if (acquired && mutex is not null)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
            mutex?.Dispose();
        }
    }
}
