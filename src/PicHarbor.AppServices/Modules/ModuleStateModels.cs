using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Canonical lifecycle state of an installed module.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModuleLifecycleState
{
    /// <summary>Installed but not yet enabled.</summary>
    NotEnabled = 0,

    /// <summary>Enabled, process launched, handshake and start completed.</summary>
    Running = 1,

    /// <summary>Previously enabled and gracefully stopped.</summary>
    Stopped = 2,

    /// <summary>Process crashed and exhausted the automatic restart limit.</summary>
    Crashed = 3,

    /// <summary>Disabled/blocked by local blacklist or policy.</summary>
    Disabled = 4
}

/// <summary>
/// Structured log entry collected by the host from a module (either via <c>host.log</c> or stderr/host events).
/// </summary>
public sealed record ModuleLogEntry(
    DateTimeOffset TimestampUtc,
    string Level,
    string Source,
    string Message,
    JsonObject? Fields = null);

/// <summary>
/// Recorded unexpected exit / crash event for diagnostics and restart-limit tracking.
/// </summary>
public sealed record ModuleCrashRecord(
    DateTimeOffset TimestampUtc,
    int? ExitCode,
    string Reason,
    int AttemptNumber);

/// <summary>
/// Last runtime status reported by a module via <c>host.status.report</c> or <c>module.health</c>.
/// </summary>
public sealed record ModuleReportedStatus(
    string Health,
    string Summary,
    DateTimeOffset ReportedAtUtc,
    JsonObject? Details = null);

/// <summary>
/// Persisted registry metadata for a single installed module.
/// </summary>
public sealed class ModuleRegistryRecord
{
    /// <summary>Unique module identifier.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>Installed semantic version.</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    /// <summary>Whether the module is configured to be enabled/auto-started.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>Whether the module has ever been enabled (distinguishes NotEnabled vs Stopped).</summary>
    [JsonPropertyName("hasBeenEnabled")]
    public bool HasBeenEnabled { get; set; }

    /// <summary>UTC timestamp when the module was installed.</summary>
    [JsonPropertyName("installedAtUtc")]
    public DateTimeOffset InstalledAtUtc { get; set; }

    /// <summary>Verified official signing key ID.</summary>
    [JsonPropertyName("signatureKeyId")]
    public string SignatureKeyId { get; set; } = "";

    /// <summary>Verified trust tier.</summary>
    [JsonPropertyName("trustTier")]
    public string TrustTier { get; set; } = ModuleTrustTiers.Official;
}

/// <summary>
/// Immutable queryable snapshot of an installed module's manifest, lifecycle state,
/// negotiated capabilities, settings, reported health, crash telemetry, and recent logs.
/// </summary>
public sealed record ModuleInfoSnapshot(
    string Id,
    string Name,
    string? NameKey,
    string? Description,
    string? DescriptionKey,
    string Version,
    string Author,
    string TrustTier,
    string SignatureKeyId,
    string MinHostApiVersion,
    string ExecutionKind,
    IReadOnlyList<string> SupportedLayers,
    ModuleLifecycleState State,
    bool Enabled,
    DateTimeOffset InstalledAtUtc,
    IReadOnlyList<string> DeclaredCapabilities,
    IReadOnlyList<string> GrantedCapabilities,
    IReadOnlyList<ModuleCommandContribution> DeclaredCommands,
    IReadOnlyList<string> RegisteredCommands,
    IReadOnlyList<string> SubscribedEvents,
    IReadOnlyList<ModuleSettingSchemaItem> SettingsSchema,
    JsonObject Settings,
    IReadOnlyDictionary<string, Dictionary<string, string>>? I18n,
    ModuleNetworkEgressDeclaration? NetworkEgress,
    ModuleReportedStatus? ReportedStatus,
    int? ProcessId,
    int RestartCount,
    int MaxAutoRestarts,
    string? LastError,
    string? DisabledReason,
    IReadOnlyList<ModuleCrashRecord> CrashHistory,
    IReadOnlyList<ModuleLogEntry> RecentLogs);
