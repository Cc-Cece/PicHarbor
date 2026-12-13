using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Validates module settings values against the module manifest's declared settings schema.
/// </summary>
public static class ModuleSettingsValidator
{
    /// <summary>Builds a <see cref="JsonObject"/> populated with all schema default values.</summary>
    public static JsonObject BuildDefaults(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var defaults = new JsonObject();
        foreach (ModuleSettingSchemaItem item in manifest.Contributions.Settings)
        {
            if (item.Default is not null)
            {
                defaults[item.Key] = item.Default.DeepClone();
            }
            else
            {
                defaults[item.Key] = item.Type switch
                {
                    ModuleSettingTypes.String => JsonValue.Create(""),
                    ModuleSettingTypes.Integer => JsonValue.Create(0L),
                    ModuleSettingTypes.Number => JsonValue.Create(0.0),
                    ModuleSettingTypes.Boolean => JsonValue.Create(false),
                    ModuleSettingTypes.Select => JsonValue.Create(item.Options?.FirstOrDefault()?.Value ?? ""),
                    _ => null
                };
            }
        }

        return defaults;
    }

    /// <summary>
    /// Validates a partial or complete patch against <paramref name="manifest"/>, merges it onto
    /// <paramref name="currentValues"/>, and returns the effective settings plus list of changed keys.
    /// </summary>
    public static (JsonObject Effective, List<string> ChangedKeys) MergeAndValidate(
        ModuleManifest manifest,
        JsonObject currentValues,
        JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(currentValues);
        ArgumentNullException.ThrowIfNull(patch);

        Dictionary<string, ModuleSettingSchemaItem> schemaByKey = manifest.Contributions.Settings
            .ToDictionary(s => s.Key, StringComparer.Ordinal);

        var next = (JsonObject)currentValues.DeepClone();
        var changed = new List<string>();

        foreach (KeyValuePair<string, JsonNode?> kv in patch)
        {
            if (!schemaByKey.TryGetValue(kv.Key, out ModuleSettingSchemaItem? schema))
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.SettingsInvalid,
                    $"Unknown setting key '{kv.Key}' for module '{manifest.Id}'.");
            }

            JsonNode? normalized = ValidateSingleValue(schema, kv.Value);
            JsonNode? previous = next.TryGetPropertyValue(kv.Key, out JsonNode? existing) ? existing : null;
            if (!JsonNode.DeepEquals(previous, normalized))
            {
                changed.Add(kv.Key);
            }

            next[kv.Key] = normalized?.DeepClone();
        }

        // Verify all required settings remain satisfied.
        foreach (ModuleSettingSchemaItem schema in manifest.Contributions.Settings)
        {
            next.TryGetPropertyValue(schema.Key, out JsonNode? val);
            ValidateSingleValue(schema, val);
        }

        return (next, changed);
    }

    /// <summary>
    /// Validates a single setting value against <paramref name="schema"/> and returns the normalized <see cref="JsonNode"/>.
    /// </summary>
    public static JsonNode? ValidateSingleValue(ModuleSettingSchemaItem schema, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (value is null)
        {
            if (schema.Required)
            {
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.SettingsInvalid,
                    $"Setting '{schema.Key}' is required.");
            }

            return null;
        }

        if (value is not JsonValue jsonVal)
        {
            throw new ModuleFrameworkException(
                ModuleErrorCodes.SettingsInvalid,
                $"Setting '{schema.Key}' must be a scalar value of type '{schema.Type}'.");
        }

        JsonElement element = JsonSerializer.SerializeToElement(jsonVal);
        switch (schema.Type)
        {
            case ModuleSettingTypes.String:
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' expects a string.");
                }

                string str = element.GetString() ?? "";
                if (schema.Required && string.IsNullOrWhiteSpace(str))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' is required and cannot be empty.");
                }

                if (schema.MinLength.HasValue && str.Length < schema.MinLength.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be at least {schema.MinLength.Value} characters.");
                }

                if (schema.MaxLength.HasValue && str.Length > schema.MaxLength.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be at most {schema.MaxLength.Value} characters.");
                }

                return JsonValue.Create(str);
            }

            case ModuleSettingTypes.Integer:
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out long intVal))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' expects an integer.");
                }

                if (schema.Min.HasValue && intVal < schema.Min.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be >= {schema.Min.Value}.");
                }

                if (schema.Max.HasValue && intVal > schema.Max.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be <= {schema.Max.Value}.");
                }

                return JsonValue.Create(intVal);
            }

            case ModuleSettingTypes.Number:
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double dblVal) || double.IsNaN(dblVal) || double.IsInfinity(dblVal))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' expects a finite number.");
                }

                if (schema.Min.HasValue && dblVal < schema.Min.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be >= {schema.Min.Value}.");
                }

                if (schema.Max.HasValue && dblVal > schema.Max.Value)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' must be <= {schema.Max.Value}.");
                }

                return JsonValue.Create(dblVal);
            }

            case ModuleSettingTypes.Boolean:
            {
                if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' expects a boolean.");
                }

                return JsonValue.Create(element.GetBoolean());
            }

            case ModuleSettingTypes.Select:
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' expects a string option value.");
                }

                string selected = element.GetString() ?? "";
                bool allowed = schema.Options?.Any(o => string.Equals(o.Value, selected, StringComparison.Ordinal)) == true;
                if (!allowed)
                {
                    throw new ModuleFrameworkException(
                        ModuleErrorCodes.SettingsInvalid,
                        $"Setting '{schema.Key}' value '{selected}' is not in allowed options.");
                }

                return JsonValue.Create(selected);
            }

            default:
                throw new ModuleFrameworkException(
                    ModuleErrorCodes.SettingsInvalid,
                    $"Unsupported setting type '{schema.Type}'.");
        }
    }
}

/// <summary>
/// Thread-safe, atomically persisted settings store for installed modules.
/// </summary>
public sealed class ModuleSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly object gate = new();
    private readonly string settingsDirectory;

    /// <summary>Creates a module settings store rooted at <paramref name="settingsDirectory"/>.</summary>
    public ModuleSettingsStore(string settingsDirectory)
    {
        this.settingsDirectory = Path.GetFullPath(settingsDirectory);
    }

    /// <summary>Loads effective settings for <paramref name="manifest"/>, merging persisted values over schema defaults.</summary>
    public JsonObject LoadEffective(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        lock (gate)
        {
            JsonObject defaults = ModuleSettingsValidator.BuildDefaults(manifest);
            string path = GetSettingsFilePath(manifest.Id);
            if (!File.Exists(path))
            {
                return defaults;
            }

            try
            {
                JsonNode? parsed = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (parsed is not JsonObject persisted)
                {
                    return defaults;
                }

                foreach (ModuleSettingSchemaItem schema in manifest.Contributions.Settings)
                {
                    if (persisted.TryGetPropertyValue(schema.Key, out JsonNode? persistedVal))
                    {
                        try
                        {
                            JsonNode? validated = ModuleSettingsValidator.ValidateSingleValue(schema, persistedVal);
                            defaults[schema.Key] = validated?.DeepClone();
                        }
                        catch (ModuleFrameworkException)
                        {
                            // Fall back to default if a persisted value became invalid after a schema update.
                        }
                    }
                }

                return defaults;
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                return defaults;
            }
        }
    }

    /// <summary>
    /// Validates <paramref name="patch"/> against <paramref name="manifest"/>, persists the merged settings atomically,
    /// and returns the new effective settings alongside the list of keys whose values changed.
    /// </summary>
    public (JsonObject Effective, List<string> ChangedKeys) SavePatch(ModuleManifest manifest, JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(patch);

        lock (gate)
        {
            JsonObject current = LoadEffective(manifest);
            (JsonObject effective, List<string> changedKeys) = ModuleSettingsValidator.MergeAndValidate(manifest, current, patch);

            Directory.CreateDirectory(settingsDirectory);
            string path = GetSettingsFilePath(manifest.Id);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, effective.ToJsonString(WriteOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);

            return (effective, changedKeys);
        }
    }

    /// <summary>Ensures default settings are persisted for a newly installed module.</summary>
    public JsonObject InitializeDefaults(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        lock (gate)
        {
            JsonObject effective = LoadEffective(manifest);
            Directory.CreateDirectory(settingsDirectory);
            string path = GetSettingsFilePath(manifest.Id);
            if (!File.Exists(path))
            {
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, effective.ToJsonString(WriteOptions), new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }

            return effective;
        }
    }

    /// <summary>Deletes persisted settings for an uninstalled module.</summary>
    public void Delete(string moduleId)
    {
        lock (gate)
        {
            string path = GetSettingsFilePath(moduleId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private string GetSettingsFilePath(string moduleId) =>
        Path.Combine(settingsDirectory, $"{moduleId}.json");
}
