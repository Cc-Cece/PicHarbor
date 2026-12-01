using System.Text.Json;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Storage;

public sealed record ConfiguredStorageRoot(string Id, string Name, string Path);

public sealed record PersistedServerSettings(
    string? PasswordHash = null,
    string? PrimaryRootId = null,
    List<ConfiguredStorageRoot>? ConfiguredRoots = null,
    string? GooglePhotosProxy = null);

/// <summary>
/// Thread-safe, atomically-persisted JSON store for server-local settings (<c>server-settings.json</c>)
/// under <see cref="ServerOptions.ResolveDataDir"/>.
/// </summary>
public sealed class ServerSettingsStore
{
    public const string SettingsFileName = "server-settings.json";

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
                    : new List<ConfiguredStorageRoot>(current.ConfiguredRoots)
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

    private static PersistedServerSettings LoadOrDefault(string path)
    {
        if (!File.Exists(path))
        {
            return new PersistedServerSettings(ConfiguredRoots: []);
        }

        try
        {
            string json = File.ReadAllText(path);
            PersistedServerSettings? loaded = JsonSerializer.Deserialize<PersistedServerSettings>(json, JsonOptions);
            return loaded is null
                ? new PersistedServerSettings(ConfiguredRoots: [])
                : loaded with { ConfiguredRoots = loaded.ConfiguredRoots ?? [] };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PersistedServerSettings(ConfiguredRoots: []);
        }
    }

    private static void PersistAtomically(string path, PersistedServerSettings settings)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
