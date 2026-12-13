using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// A local blacklist/takedown entry blocking a module ID (optionally scoped to a specific version).
/// Remote distribution via <c>harbor_remote</c> is intentionally deferred beyond v1.
/// </summary>
public sealed record ModuleBlacklistEntry(
    [property: JsonPropertyName("moduleId")] string ModuleId,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("addedAtUtc")] DateTimeOffset AddedAtUtc)
{
    /// <summary>Returns true if this entry matches the given module ID and version.</summary>
    public bool Matches(string moduleId, string version)
    {
        if (!string.Equals(ModuleId, moduleId, StringComparison.Ordinal))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(Version)
            || string.Equals(Version, "*", StringComparison.Ordinal)
            || string.Equals(Version, version, StringComparison.Ordinal);
    }
}

/// <summary>
/// Result of querying <see cref="IModuleBlacklistStore"/> for a module ID and version.
/// </summary>
public sealed record ModuleBlacklistMatch(bool IsBlacklisted, ModuleBlacklistEntry? Entry = null);

/// <summary>
/// Persisted container for local module blacklist entries.
/// </summary>
public sealed class ModuleBlacklistSnapshot
{
    /// <summary>Schema version for future remote-feed compatibility.</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Revision number reserved for future <c>harbor_remote</c> blacklist sync.</summary>
    [JsonPropertyName("revision")]
    public int Revision { get; init; }

    /// <summary>Blocked module entries.</summary>
    [JsonPropertyName("entries")]
    public List<ModuleBlacklistEntry> Entries { get; init; } = [];
}

/// <summary>
/// Checkpoint store consulted during module install and enable operations.
/// </summary>
public interface IModuleBlacklistStore
{
    /// <summary>Checks whether <paramref name="moduleId"/> at <paramref name="version"/> is blacklisted.</summary>
    ModuleBlacklistMatch Check(string moduleId, string version);

    /// <summary>Returns all active local blacklist entries.</summary>
    IReadOnlyList<ModuleBlacklistEntry> List();

    /// <summary>Adds or updates a local blacklist entry.</summary>
    void Add(ModuleBlacklistEntry entry);

    /// <summary>Removes a matching local blacklist entry.</summary>
    bool Remove(string moduleId, string? version = null);
}

/// <summary>
/// Thread-safe, atomically persisted JSON file implementation of <see cref="IModuleBlacklistStore"/>.
/// </summary>
public sealed class JsonFileModuleBlacklistStore : IModuleBlacklistStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object gate = new();
    private readonly string filePath;

    /// <summary>Creates a blacklist store backed by <paramref name="filePath"/>.</summary>
    public JsonFileModuleBlacklistStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Blacklist file path is required.", nameof(filePath));
        }

        this.filePath = Path.GetFullPath(filePath);
    }

    /// <inheritdoc />
    public ModuleBlacklistMatch Check(string moduleId, string version)
    {
        lock (gate)
        {
            ModuleBlacklistSnapshot snapshot = LoadUnlocked();
            foreach (ModuleBlacklistEntry entry in snapshot.Entries)
            {
                if (entry.Matches(moduleId, version))
                {
                    return new ModuleBlacklistMatch(true, entry);
                }
            }

            return new ModuleBlacklistMatch(false);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ModuleBlacklistEntry> List()
    {
        lock (gate)
        {
            return LoadUnlocked().Entries.ToList();
        }
    }

    /// <inheritdoc />
    public void Add(ModuleBlacklistEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (gate)
        {
            ModuleBlacklistSnapshot snapshot = LoadUnlocked();
            snapshot.Entries.RemoveAll(e =>
                string.Equals(e.ModuleId, entry.ModuleId, StringComparison.Ordinal)
                && string.Equals(e.Version ?? "", entry.Version ?? "", StringComparison.Ordinal));
            snapshot.Entries.Add(entry);
            SaveUnlocked(snapshot);
        }
    }

    /// <inheritdoc />
    public bool Remove(string moduleId, string? version = null)
    {
        lock (gate)
        {
            ModuleBlacklistSnapshot snapshot = LoadUnlocked();
            int removed = snapshot.Entries.RemoveAll(e =>
                string.Equals(e.ModuleId, moduleId, StringComparison.Ordinal)
                && (version is null || string.Equals(e.Version ?? "", version, StringComparison.Ordinal)));
            if (removed > 0)
            {
                SaveUnlocked(snapshot);
            }

            return removed > 0;
        }
    }

    private ModuleBlacklistSnapshot LoadUnlocked()
    {
        if (!File.Exists(filePath))
        {
            return new ModuleBlacklistSnapshot();
        }

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<ModuleBlacklistSnapshot>(json, JsonOptions)
                ?? new ModuleBlacklistSnapshot();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new ModuleBlacklistSnapshot();
        }
    }

    private void SaveUnlocked(ModuleBlacklistSnapshot snapshot)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot, JsonOptions), new UTF8Encoding(false));
        File.Move(tempPath, filePath, overwrite: true);
    }
}
