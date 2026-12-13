using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Represents a parsed major.minor API version used for host/module compatibility checks.
/// </summary>
public readonly record struct ModuleApiVersion(int Major, int Minor) : IComparable<ModuleApiVersion>
{
    /// <summary>Attempts to parse a <c>major.minor</c> version string.</summary>
    public static bool TryParse(string? raw, out ModuleApiVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string[] parts = raw.Trim().Split('.');
        if (parts.Length != 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out int major) || major < 0
            || !int.TryParse(parts[1], out int minor) || minor < 0)
        {
            return false;
        }

        version = new ModuleApiVersion(major, minor);
        return true;
    }

    /// <summary>
    /// Returns true if a host implementing <paramref name="hostVersion"/> satisfies a module
    /// requiring <paramref name="minRequiredVersion"/> (same major version and host minor &gt;= required minor).
    /// </summary>
    public static bool IsHostCompatible(ModuleApiVersion hostVersion, ModuleApiVersion minRequiredVersion) =>
        hostVersion.Major == minRequiredVersion.Major && hostVersion.Minor >= minRequiredVersion.Minor;

    /// <inheritdoc />
    public int CompareTo(ModuleApiVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        return cmp != 0 ? cmp : Minor.CompareTo(other.Minor);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Major}.{Minor}";
}

/// <summary>
/// Process launch configuration for the <see cref="ModuleExecutionLayers.NativeProcess"/> layer.
/// </summary>
public sealed class ModuleProcessEntry
{
    /// <summary>Executable name, relative package path, or <c>@python</c> token.</summary>
    [JsonPropertyName("command")]
    public string Command { get; init; } = "";

    /// <summary>Command-line arguments passed to the entry command.</summary>
    [JsonPropertyName("args")]
    public List<string> Args { get; init; } = [];

    /// <summary>Relative working directory inside the module package (defaults to <c>.</c>).</summary>
    [JsonPropertyName("workingDirectory")]
    public string? WorkingDirectory { get; init; }

    /// <summary>Optional non-secret environment variables declared by the module.</summary>
    [JsonPropertyName("env")]
    public Dictionary<string, string>? Env { get; init; }

    /// <summary>Optional OS-specific entry overrides keyed by <c>windows</c>, <c>linux</c>, <c>macos</c>.</summary>
    [JsonPropertyName("platformOverrides")]
    public Dictionary<string, ModuleProcessEntry>? PlatformOverrides { get; init; }
}

/// <summary>
/// Layer-neutral execution specification allowing future declarative, JS sandbox, remote server,
/// and native process modules to share the same manifest format.
/// </summary>
public sealed class ModuleExecutionSpec
{
    /// <summary>Primary execution layer (see <see cref="ModuleExecutionLayers"/>).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    /// <summary>Optional list of execution layers supported by this package.</summary>
    [JsonPropertyName("supportedLayers")]
    public List<string>? SupportedLayers { get; init; }

    /// <summary>Entry command definition when <see cref="Kind"/> is <c>native_process</c>.</summary>
    [JsonPropertyName("entry")]
    public ModuleProcessEntry? Entry { get; init; }

    /// <summary>Reserved entry descriptor for <c>js_sandbox</c> modules.</summary>
    [JsonPropertyName("script")]
    public string? Script { get; init; }

    /// <summary>Reserved descriptor for <c>declarative</c> modules.</summary>
    [JsonPropertyName("declarative")]
    public JsonObject? Declarative { get; init; }

    /// <summary>Reserved descriptor for <c>remote_server</c> modules.</summary>
    [JsonPropertyName("remote")]
    public JsonObject? Remote { get; init; }

    /// <summary>Returns the effective set of layers advertised by this manifest.</summary>
    public IReadOnlyList<string> GetEffectiveLayers()
    {
        var layers = new List<string>();
        if (!string.IsNullOrWhiteSpace(Kind))
        {
            layers.Add(Kind.Trim());
        }

        if (SupportedLayers is { Count: > 0 })
        {
            foreach (string layer in SupportedLayers)
            {
                if (!string.IsNullOrWhiteSpace(layer) && !layers.Contains(layer.Trim(), StringComparer.Ordinal))
                {
                    layers.Add(layer.Trim());
                }
            }
        }

        return layers;
    }
}

/// <summary>
/// Select option for a <c>select</c>-type setting schema item.
/// </summary>
public sealed class ModuleSettingOption
{
    /// <summary>Persisted option value.</summary>
    [JsonPropertyName("value")]
    public string Value { get; init; } = "";

    /// <summary>Localization key for the option display label.</summary>
    [JsonPropertyName("labelKey")]
    public string LabelKey { get; init; } = "";

    /// <summary>Optional fallback label if localization key is missing.</summary>
    [JsonPropertyName("label")]
    public string? Label { get; init; }
}

/// <summary>
/// Declarative schema for a single module setting rendered and persisted by the host.
/// </summary>
public sealed class ModuleSettingSchemaItem
{
    /// <summary>Unique setting key within this module.</summary>
    [JsonPropertyName("key")]
    public string Key { get; init; } = "";

    /// <summary>Setting type (<c>string</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>select</c>).</summary>
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    /// <summary>Default value matching <see cref="Type"/>.</summary>
    [JsonPropertyName("default")]
    public JsonNode? Default { get; init; }

    /// <summary>Localization key for the setting label.</summary>
    [JsonPropertyName("labelKey")]
    public string LabelKey { get; init; } = "";

    /// <summary>Optional fallback display label.</summary>
    [JsonPropertyName("label")]
    public string? Label { get; init; }

    /// <summary>Optional localization key for helper description text.</summary>
    [JsonPropertyName("descriptionKey")]
    public string? DescriptionKey { get; init; }

    /// <summary>Optional fallback helper description text.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Whether a non-empty value is required.</summary>
    [JsonPropertyName("required")]
    public bool Required { get; init; }

    /// <summary>Whether the UI should mask the input (for secret strings).</summary>
    [JsonPropertyName("secret")]
    public bool Secret { get; init; }

    /// <summary>Optional minimum numeric value for <c>integer</c>/<c>number</c>.</summary>
    [JsonPropertyName("min")]
    public double? Min { get; init; }

    /// <summary>Optional maximum numeric value for <c>integer</c>/<c>number</c>.</summary>
    [JsonPropertyName("max")]
    public double? Max { get; init; }

    /// <summary>Optional minimum string length for <c>string</c>.</summary>
    [JsonPropertyName("minLength")]
    public int? MinLength { get; init; }

    /// <summary>Optional maximum string length for <c>string</c>.</summary>
    [JsonPropertyName("maxLength")]
    public int? MaxLength { get; init; }

    /// <summary>Allowed options when <see cref="Type"/> is <c>select</c>.</summary>
    [JsonPropertyName("options")]
    public List<ModuleSettingOption>? Options { get; init; }
}

/// <summary>
/// Declarative command contribution exposed by a module.
/// </summary>
public sealed class ModuleCommandContribution
{
    /// <summary>Command identifier unique within the module.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>Fallback display title.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>Localization key for the command title.</summary>
    [JsonPropertyName("titleKey")]
    public string? TitleKey { get; init; }

    /// <summary>Fallback description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Localization key for the command description.</summary>
    [JsonPropertyName("descriptionKey")]
    public string? DescriptionKey { get; init; }
}

/// <summary>
/// Declarative contribution points declared by a module manifest (never hardcoded in the host).
/// </summary>
public sealed class ModuleContributions
{
    /// <summary>Settings schema items rendered and persisted by the host.</summary>
    [JsonPropertyName("settings")]
    public List<ModuleSettingSchemaItem> Settings { get; init; } = [];

    /// <summary>Commands exposed by the module when <c>commands.register</c> is granted.</summary>
    [JsonPropertyName("commands")]
    public List<ModuleCommandContribution> Commands { get; init; } = [];

    /// <summary>Event topics the module intends to subscribe to when <c>events.subscribe</c> is granted.</summary>
    [JsonPropertyName("events")]
    public List<string> Events { get; init; } = [];

    /// <summary>Reserved UI contribution points for future declarative/JS/remote UI layers.</summary>
    [JsonPropertyName("ui")]
    public JsonObject? Ui { get; init; }
}

/// <summary>
/// Parsed PicHarbor module manifest (<c>module.json</c>).
/// </summary>
public sealed class ModuleManifest
{
    /// <summary>Manifest schema version (currently 1).</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = ModuleConstants.ManifestSchemaVersion;

    /// <summary>Globally unique module identifier (e.g. <c>picharbor.sample.echo</c>).</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>Human-readable module name (fallback when <see cref="NameKey"/> is absent).</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>Optional localization key for the module name.</summary>
    [JsonPropertyName("nameKey")]
    public string? NameKey { get; init; }

    /// <summary>Optional human-readable description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Optional localization key for the module description.</summary>
    [JsonPropertyName("descriptionKey")]
    public string? DescriptionKey { get; init; }

    /// <summary>Semantic version string (e.g. <c>1.0.0</c>).</summary>
    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    /// <summary>Module author or publisher display string.</summary>
    [JsonPropertyName("author")]
    public string Author { get; init; } = "";

    /// <summary>Trust tier (<c>official</c> or <c>third_party</c>).</summary>
    [JsonPropertyName("trustTier")]
    public string TrustTier { get; init; } = ModuleTrustTiers.Official;

    /// <summary>Minimum required host module API version (e.g. <c>1.0</c>).</summary>
    [JsonPropertyName("minHostApiVersion")]
    public string MinHostApiVersion { get; init; } = "";

    /// <summary>Execution layer specification.</summary>
    [JsonPropertyName("execution")]
    public ModuleExecutionSpec? Execution { get; init; }

    /// <summary>Required host capabilities declared by this module.</summary>
    [JsonPropertyName("capabilities")]
    public List<string> Capabilities { get; init; } = [];

    /// <summary>Optional network egress declaration when <c>network.egress</c> is requested.</summary>
    [JsonPropertyName("networkEgress")]
    public ModuleNetworkEgressDeclaration? NetworkEgress { get; init; }

    /// <summary>Declarative contribution points (settings, commands, events, reserved UI).</summary>
    [JsonPropertyName("contributions")]
    public ModuleContributions Contributions { get; init; } = new();

    /// <summary>
    /// Optional inline localization tables keyed by BCP-47 locale (<c>zh-CN</c>, <c>en-US</c>, <c>zh-HK</c>).
    /// </summary>
    [JsonPropertyName("i18n")]
    public Dictionary<string, Dictionary<string, string>>? I18n { get; init; }
}

/// <summary>
/// Parses and strictly validates <see cref="ModuleManifest"/> documents.
/// </summary>
public static partial class ModuleManifestParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    [GeneratedRegex("^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleIdRegex();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();

    [GeneratedRegex("^[a-zA-Z][a-zA-Z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();

    /// <summary>Loads and validates <c>module.json</c> from a module package directory.</summary>
    public static ModuleManifest LoadFromDirectory(string packageDirectory, string? hostApiVersion = null)
    {
        string manifestPath = Path.Combine(packageDirectory, ModuleConstants.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestMissing,
                $"Module package is missing {ModuleConstants.ManifestFileName}.");
        }

        FileInfo info = new(manifestPath);
        if (info.Length > ModuleConstants.MaxManifestBytes)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"{ModuleConstants.ManifestFileName} exceeds maximum allowed size of {ModuleConstants.MaxManifestBytes} bytes.");
        }

        string json = File.ReadAllText(manifestPath);
        return ParseAndValidate(json, hostApiVersion);
    }

    /// <summary>Parses a JSON string and validates all manifest invariants.</summary>
    public static ModuleManifest ParseAndValidate(string json, string? hostApiVersion = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ManifestInvalid, "Manifest JSON is empty.");
        }

        ModuleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ModuleManifest>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Failed to parse {ModuleConstants.ManifestFileName}: {ex.Message}",
                ex);
        }

        if (manifest is null)
        {
            throw new ModuleFrameworkException(ModuleErrorCodes.ManifestInvalid, "Manifest JSON decoded to null.");
        }

        Validate(manifest, hostApiVersion);
        return manifest;
    }

    /// <summary>Validates a parsed <see cref="ModuleManifest"/>.</summary>
    public static void Validate(ModuleManifest manifest, string? hostApiVersion = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest.SchemaVersion != ModuleConstants.ManifestSchemaVersion)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Unsupported manifest schemaVersion '{manifest.SchemaVersion}'. Expected {ModuleConstants.ManifestSchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Id) || manifest.Id.Length is < 3 or > 80 || !ModuleIdRegex().IsMatch(manifest.Id))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Invalid module id '{manifest.Id}'. Expected lowercase dot/dash/underscore identifier (3-80 chars).");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 120)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                "Manifest 'name' is required and must be at most 120 characters.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Version) || !SemVerRegex().IsMatch(manifest.Version))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Invalid semantic version '{manifest.Version}'.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Author) || manifest.Author.Length > 120)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                "Manifest 'author' is required and must be at most 120 characters.");
        }

        if (!ModuleTrustTiers.AllKnown.Contains(manifest.TrustTier))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Unknown trustTier '{manifest.TrustTier}'. Allowed: official, third_party.");
        }

        if (!ModuleApiVersion.TryParse(manifest.MinHostApiVersion, out ModuleApiVersion minRequired))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Invalid minHostApiVersion '{manifest.MinHostApiVersion}'. Expected 'major.minor' (e.g. '1.0').");
        }

        string effectiveHostVersionStr = hostApiVersion ?? ModuleConstants.HostApiVersion;
        if (ModuleApiVersion.TryParse(effectiveHostVersionStr, out ModuleApiVersion currentHost)
            && !ModuleApiVersion.IsHostCompatible(currentHost, minRequired))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.IncompatibleHostApi,
                $"Module '{manifest.Id}' requires host API {minRequired}, but this host provides {currentHost}.");
        }

        ValidateExecution(manifest.Execution);
        ValidateCapabilities(manifest.Capabilities, manifest.NetworkEgress);
        ValidateContributions(manifest.Contributions);
    }

    private static void ValidateExecution(ModuleExecutionSpec? execution)
    {
        if (execution is null || string.IsNullOrWhiteSpace(execution.Kind))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                "Manifest 'execution.kind' is required.");
        }

        if (!ModuleExecutionLayers.AllKnown.Contains(execution.Kind))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Unknown execution.kind '{execution.Kind}'. Allowed: declarative, js_sandbox, remote_server, native_process.");
        }

        if (execution.SupportedLayers is not null)
        {
            foreach (string layer in execution.SupportedLayers)
            {
                if (!ModuleExecutionLayers.AllKnown.Contains(layer))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.ManifestInvalid,
                        $"Unknown execution.supportedLayers entry '{layer}'.");
                }
            }
        }

        if (string.Equals(execution.Kind, ModuleExecutionLayers.NativeProcess, StringComparison.Ordinal))
        {
            ValidateProcessEntry(execution.Entry, "execution.entry");
            if (execution.Entry?.PlatformOverrides is not null)
            {
                foreach ((string platform, ModuleProcessEntry overrideEntry) in execution.Entry.PlatformOverrides)
                {
                    ValidateProcessEntry(overrideEntry, $"execution.entry.platformOverrides.{platform}");
                }
            }
        }
    }

    private static void ValidateProcessEntry(ModuleProcessEntry? entry, string pathLabel)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.Command))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Manifest '{pathLabel}.command' is required for native_process modules.");
        }

        if (entry.Command.Contains('\0') || entry.Command.Contains("..", StringComparison.Ordinal))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                $"Manifest '{pathLabel}.command' contains disallowed path traversal or null characters.");
        }

        if (!string.IsNullOrWhiteSpace(entry.WorkingDirectory))
        {
            if (Path.IsPathRooted(entry.WorkingDirectory) || entry.WorkingDirectory.Contains("..", StringComparison.Ordinal))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Manifest '{pathLabel}.workingDirectory' must be a relative path inside the module package.");
            }
        }
    }

    private static void ValidateCapabilities(List<string>? capabilities, ModuleNetworkEgressDeclaration? egress)
    {
        if (capabilities is null)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string cap in capabilities)
        {
            if (string.IsNullOrWhiteSpace(cap) || !ModuleCapabilities.AllKnown.Contains(cap))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Unknown capability '{cap}'.");
            }

            if (!seen.Add(cap))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Duplicate capability '{cap}' in manifest.");
            }
        }

        if (egress is not null && !seen.Contains(ModuleCapabilities.NetworkEgress))
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.ManifestInvalid,
                "Manifest specifies 'networkEgress' declaration without requesting the 'network.egress' capability.");
        }

        if (egress is not null)
        {
            egress.Validate();
        }
    }

    private static void ValidateContributions(ModuleContributions? contributions)
    {
        if (contributions is null)
        {
            return;
        }

        var settingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (ModuleSettingSchemaItem item in contributions.Settings)
        {
            if (string.IsNullOrWhiteSpace(item.Key) || !IdentifierRegex().IsMatch(item.Key))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Invalid setting schema key '{item.Key}'.");
            }

            if (!settingKeys.Add(item.Key))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Duplicate setting schema key '{item.Key}'.");
            }

            if (!ModuleSettingTypes.AllKnown.Contains(item.Type))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Unknown setting type '{item.Type}' for key '{item.Key}'.");
            }

            if (string.IsNullOrWhiteSpace(item.LabelKey) && string.IsNullOrWhiteSpace(item.Label))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Setting '{item.Key}' must declare 'labelKey' (or fallback 'label').");
            }

            if (item.Min.HasValue && item.Max.HasValue && item.Min.Value > item.Max.Value)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Setting '{item.Key}' has min > max.");
            }

            if (item.MinLength.HasValue && item.MaxLength.HasValue && item.MinLength.Value > item.MaxLength.Value)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Setting '{item.Key}' has minLength > maxLength.");
            }

            if (string.Equals(item.Type, ModuleSettingTypes.Select, StringComparison.Ordinal))
            {
                if (item.Options is not { Count: > 0 })
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.ManifestInvalid,
                        $"Select setting '{item.Key}' must define at least one option.");
                }

                var optValues = new HashSet<string>(StringComparer.Ordinal);
                foreach (ModuleSettingOption opt in item.Options)
                {
                    if (string.IsNullOrWhiteSpace(opt.Value) || !optValues.Add(opt.Value))
                    {
                        throw new ModuleFrameworkException(
                            ModuleErrorCodes.ManifestInvalid,
                            $"Select setting '{item.Key}' contains an empty or duplicate option value '{opt.Value}'.");
                    }

                    if (string.IsNullOrWhiteSpace(opt.LabelKey) && string.IsNullOrWhiteSpace(opt.Label))
                    {
                        throw new ModuleFrameworkException(
                            ModuleErrorCodes.ManifestInvalid,
                            $"Select setting '{item.Key}' option '{opt.Value}' must declare 'labelKey' or 'label'.");
                    }
                }
            }

            if (item.Default is not null)
            {
                ModuleSettingsValidator.ValidateSingleValue(item, item.Default);
            }
        }

        var commandIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ModuleCommandContribution cmd in contributions.Commands)
        {
            if (string.IsNullOrWhiteSpace(cmd.Id) || !IdentifierRegex().IsMatch(cmd.Id))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Invalid command contribution id '{cmd.Id}'.");
            }

            if (!commandIds.Add(cmd.Id))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Duplicate command contribution id '{cmd.Id}'.");
            }
        }

        foreach (string topic in contributions.Events)
        {
            if (string.IsNullOrWhiteSpace(topic) || topic.Length > 100)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.ManifestInvalid,
                    $"Invalid event contribution topic '{topic}'.");
            }
        }
    }
}
