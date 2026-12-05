namespace PicHarbor.Core.Platform;

/// <summary>
/// Cross-platform per-RID <c>python-build-standalone</c> runtime provider.
/// Resolves a pre-fetched, hash-verified private Python runtime for the target RID and
/// never falls back to system <c>PATH</c> Python.
/// </summary>
public sealed class StandalonePythonRuntimeProvider : IPythonRuntimeProvider
{
    /// <summary>Environment variable overriding the root directory containing per-RID runtime folders.</summary>
    public const string RuntimeDirEnvVar = "PICHARBOR_PYTHON_RUNTIME_DIR";

    /// <summary>Marker filename written by <c>tools/fetch_python_runtime.py</c> recording the verified archive SHA-256.</summary>
    public const string Sha256MarkerFileName = "python_runtime_sha256.txt";

    private readonly string runtimeIdentifier;
    private readonly string platformName;
    private readonly PythonRuntimeManifest? manifest;
    private readonly string? defaultRuntimeBaseDir;

    /// <summary>Creates a provider for the current host OS/RID or an explicit RID (for testing).</summary>
    public StandalonePythonRuntimeProvider(
        string? runtimeIdentifier = null,
        string? platformName = null,
        PythonRuntimeManifest? manifest = null,
        string? defaultRuntimeBaseDir = null)
    {
        this.runtimeIdentifier = string.IsNullOrWhiteSpace(runtimeIdentifier)
            ? PythonRuntimePlatform.CurrentRuntimeIdentifier
            : runtimeIdentifier;
        this.platformName = string.IsNullOrWhiteSpace(platformName)
            ? PythonRuntimePlatform.CurrentPlatformName
            : platformName;
        this.manifest = manifest;
        this.defaultRuntimeBaseDir = defaultRuntimeBaseDir;
    }

    /// <inheritdoc />
    public string PlatformName => platformName;

    /// <inheritdoc />
    public string RuntimeIdentifier => runtimeIdentifier;

    /// <inheritdoc />
    public bool IsSupported =>
        runtimeIdentifier is "win-x64" or "linux-x64" or "osx-arm64" or "osx-x64";

    /// <inheritdoc />
    public PythonRuntimeDescriptor EnsureRuntime(string? runtimeRootDirectory = null)
    {
        if (!IsSupported)
        {
            throw new PythonRuntimeException(
                "PYTHON_RUNTIME_UNSUPPORTED_RID",
                $"No standalone Python runtime is defined for RID '{runtimeIdentifier}'.");
        }

        string relativeExe = ResolveRelativeExecutablePath();
        string ridDir = ResolveRidDirectory(runtimeRootDirectory, relativeExe);
        string fullExe = Path.GetFullPath(Path.Combine(ridDir, relativeExe.Replace('/', Path.DirectorySeparatorChar)));

        if (!File.Exists(fullExe))
        {
            throw new PythonRuntimeException(
                "PYTHON_RUNTIME_MISSING",
                $"Bundled Python runtime for RID '{runtimeIdentifier}' was not found at '{fullExe}'. " +
                $"Run 'python3 tools/fetch_python_runtime.py --rid {runtimeIdentifier}' to provision it (PATH Python is never used).");
        }

        if (manifest is not null && manifest.TryGetEntry(runtimeIdentifier, out PythonRuntimeEntry? entry) && entry is not null)
        {
            string markerPath = Path.Combine(ridDir, Sha256MarkerFileName);
            if (File.Exists(markerPath))
            {
                string recorded = File.ReadAllText(markerPath).Trim();
                if (!string.Equals(recorded, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PythonRuntimeException(
                        "PYTHON_RUNTIME_HASH_MISMATCH",
                        $"Python runtime SHA-256 marker mismatch for RID '{runtimeIdentifier}'. Re-run tools/fetch_python_runtime.py.");
                }
            }
        }

        return new PythonRuntimeDescriptor(
            ExecutablePath: fullExe,
            RuntimeDirectory: ridDir,
            RuntimeIdentifier: runtimeIdentifier,
            PlatformName: platformName,
            IsIsolatedRuntime: true);
    }

    private string ResolveRidDirectory(string? runtimeRootDirectory, string relativeExe)
    {
        string normalizedRelExe = relativeExe.Replace('/', Path.DirectorySeparatorChar);

        if (!string.IsNullOrWhiteSpace(runtimeRootDirectory))
        {
            string direct = Path.Combine(runtimeRootDirectory, runtimeIdentifier);
            if (File.Exists(Path.Combine(direct, normalizedRelExe)))
            {
                return direct;
            }

            if (File.Exists(Path.Combine(runtimeRootDirectory, normalizedRelExe)))
            {
                return runtimeRootDirectory;
            }
        }

        string? envDir = Environment.GetEnvironmentVariable(RuntimeDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            string envRid = Path.Combine(envDir, runtimeIdentifier);
            if (File.Exists(Path.Combine(envRid, normalizedRelExe)))
            {
                return envRid;
            }

            if (File.Exists(Path.Combine(envDir, normalizedRelExe)))
            {
                return envDir;
            }
        }

        string baseDir = !string.IsNullOrWhiteSpace(defaultRuntimeBaseDir)
            ? defaultRuntimeBaseDir
            : Path.Combine(AppContext.BaseDirectory, "runtimes");

        string bundledRidDir = Path.Combine(baseDir, runtimeIdentifier);
        if (File.Exists(Path.Combine(bundledRidDir, normalizedRelExe)))
        {
            return bundledRidDir;
        }

        if (!string.IsNullOrWhiteSpace(runtimeRootDirectory))
        {
            string direct = Path.Combine(runtimeRootDirectory, runtimeIdentifier);
            return Directory.Exists(direct) ? direct : runtimeRootDirectory;
        }

        if (!string.IsNullOrWhiteSpace(envDir))
        {
            string envRid = Path.Combine(envDir, runtimeIdentifier);
            return Directory.Exists(envRid) ? envRid : envDir;
        }

        return bundledRidDir;
    }

    private string ResolveRelativeExecutablePath()
    {
        if (manifest is not null && manifest.TryGetEntry(runtimeIdentifier, out PythonRuntimeEntry? entry) && entry is not null)
        {
            return entry.RelativeExecutablePath;
        }

        return runtimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase)
            ? "python/python.exe"
            : "python/bin/python3";
    }
}
