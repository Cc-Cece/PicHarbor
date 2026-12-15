using System.Security.Cryptography;
using System.Text.Json;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Exception thrown when a bundled private Python runtime is missing, unsupported, or fails integrity verification.
/// </summary>
public sealed class PythonRuntimeException(string errorCode, string message, Exception? inner = null)
    : InvalidOperationException(message, inner)
{
    /// <summary>Stable machine-readable error code (e.g. <c>PYTHON_RUNTIME_MISSING</c>).</summary>
    public string ErrorCode { get; } = errorCode;
}

/// <summary>
/// Pinned per-RID archive metadata for a <c>python-build-standalone</c> runtime.
/// </summary>
public sealed record PythonRuntimeEntry(
    string RuntimeIdentifier,
    string PlatformName,
    string FileName,
    string Url,
    string Sha256,
    string RelativeExecutablePath);

/// <summary>
/// Parsed <c>python-runtime.manifest.json</c> with SHA-256 verification helpers.
/// </summary>
public sealed class PythonRuntimeManifest
{
    /// <summary>Release tag of the pinned <c>python-build-standalone</c> distribution.</summary>
    public string ReleaseTag { get; }

    /// <summary>CPython version string (e.g. <c>3.12.9</c>).</summary>
    public string PythonVersion { get; }

    /// <summary>Per-RID runtime entries keyed by canonical .NET RID.</summary>
    public IReadOnlyDictionary<string, PythonRuntimeEntry> Runtimes { get; }

    private PythonRuntimeManifest(
        string releaseTag,
        string pythonVersion,
        Dictionary<string, PythonRuntimeEntry> runtimes)
    {
        ReleaseTag = releaseTag;
        PythonVersion = pythonVersion;
        Runtimes = runtimes;
    }

    /// <summary>Loads and parses a manifest JSON file from disk.</summary>
    public static PythonRuntimeManifest LoadFromFile(string manifestPath) =>
        Parse(File.ReadAllText(manifestPath));

    /// <summary>Parses a <c>python-runtime.manifest.json</c> document.</summary>
    public static PythonRuntimeManifest Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string releaseTag = root.GetProperty("releaseTag").GetString()
            ?? throw new InvalidDataException("Missing 'releaseTag' in python runtime manifest.");
        string pythonVersion = root.GetProperty("pythonVersion").GetString()
            ?? throw new InvalidDataException("Missing 'pythonVersion' in python runtime manifest.");

        JsonElement runtimesEl = root.GetProperty("runtimes");
        var map = new Dictionary<string, PythonRuntimeEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty prop in runtimesEl.EnumerateObject())
        {
            JsonElement val = prop.Value;
            string rid = prop.Name;
            string platform = val.GetProperty("platform").GetString() ?? "";
            string fileName = val.GetProperty("fileName").GetString() ?? "";
            string url = val.GetProperty("url").GetString() ?? "";
            string sha256 = val.GetProperty("sha256").GetString() ?? "";
            string relExe = val.GetProperty("relativeExecutablePath").GetString() ?? "";

            if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(sha256) || string.IsNullOrWhiteSpace(relExe))
            {
                throw new InvalidDataException($"Incomplete runtime entry for RID '{rid}'.");
            }

            map[rid] = new PythonRuntimeEntry(rid, platform, fileName, url, sha256.Trim().ToLowerInvariant(), relExe);
        }

        return new PythonRuntimeManifest(releaseTag, pythonVersion, map);
    }

    /// <summary>Looks up a pinned runtime entry for <paramref name="runtimeIdentifier"/>.</summary>
    public bool TryGetEntry(string runtimeIdentifier, out PythonRuntimeEntry? entry) =>
        Runtimes.TryGetValue(runtimeIdentifier, out entry);

    /// <summary>Computes the lowercase hex SHA-256 digest of a file on disk.</summary>
    public static string ComputeFileSha256(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Verifies that <paramref name="archivePath"/> matches <paramref name="expectedSha256"/>.</summary>
    public static bool VerifyArchiveSha256(string archivePath, string expectedSha256)
    {
        if (!File.Exists(archivePath) || string.IsNullOrWhiteSpace(expectedSha256))
        {
            return false;
        }

        string actual = ComputeFileSha256(archivePath);
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
