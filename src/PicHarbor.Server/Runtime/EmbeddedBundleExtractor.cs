using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PicHarbor.Server.Runtime;

/// <summary>
/// Extracts companion component bundles embedded inside the single-file <c>PicHarbor.Server</c> executable
/// into <c>&lt;DataDir&gt;/runtime-cache/</c> with SHA-256 marker verification so identical versions are reused
/// immediately without re-extraction.
/// Side-by-side directories next to the executable (e.g. <c>native/</c>, <c>webview2-host/</c>, <c>login-helper/</c>,
/// <c>runtimes/</c>) always take precedence as a local debug fallback.
/// </summary>
public static class EmbeddedBundleExtractor
{
    public const string ResourcePrefix = "PicHarbor.Server.Bundles.";
    public const string NativeResourceName = ResourcePrefix + "bundle-native.zip";
    public const string WebView2ResourceName = ResourcePrefix + "bundle-webview2-host.zip";
    public const string VaultResourceName = ResourcePrefix + "bundle-vault.zip";
    public const string PythonResourceName = ResourcePrefix + "bundle-python.zip";
    public const string LoginHelperResourceName = ResourcePrefix + "bundle-login-helper.zip";
    public const string WwwRootResourceName = ResourcePrefix + "bundle-wwwroot.zip";

    private const string ShaMarkerFileName = ".bundle.sha256";
    private static readonly object Sync = new();

    public static string? NativeDir { get; private set; }
    public static string? WebView2HostDir { get; private set; }
    public static string? VaultServiceDir { get; private set; }
    public static string? PythonRuntimeRootDir { get; private set; }
    public static string? LoginHelperDir { get; private set; }
    public static string? WwwRootDir { get; private set; }
    public static string? GalleryAssetsDir { get; private set; }

    public static void EnsureExtracted(string dataDir)
    {
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            return;
        }

        lock (Sync)
        {
            string cacheRoot = Path.Combine(Path.GetFullPath(dataDir), "runtime-cache");
            string rid = ResolveCurrentRid();
            Assembly asm = typeof(EmbeddedBundleExtractor).Assembly;

            // 1. Native media libraries (libheif / libde265 / ffmpeg)
            string sideBySideNative = Path.Combine(AppContext.BaseDirectory, "native", rid);
            if (Directory.Exists(sideBySideNative))
            {
                NativeDir = sideBySideNative;
            }
            else
            {
                NativeDir = ExtractIfEmbedded(asm, NativeResourceName, Path.Combine(cacheRoot, "native", rid), makeExecutables: !OperatingSystem.IsWindows());
            }

            // 2. Windows WebView2 login host
            string sideBySideWv2 = Path.Combine(AppContext.BaseDirectory, "webview2-host");
            if (Directory.Exists(sideBySideWv2))
            {
                WebView2HostDir = sideBySideWv2;
            }
            else if (OperatingSystem.IsWindows())
            {
                WebView2HostDir = ExtractIfEmbedded(asm, WebView2ResourceName, Path.Combine(cacheRoot, "webview2-host"), makeExecutables: false);
            }

            // 3. Standalone Python runtime (macOS / Linux)
            string sideBySideRuntimes = Path.Combine(AppContext.BaseDirectory, "runtimes");
            if (Directory.Exists(Path.Combine(sideBySideRuntimes, rid)))
            {
                PythonRuntimeRootDir = sideBySideRuntimes;
            }
            else if (!OperatingSystem.IsWindows())
            {
                string? extractedPy = ExtractIfEmbedded(asm, PythonResourceName, Path.Combine(cacheRoot, "runtimes", rid), makeExecutables: true);
                if (!string.IsNullOrWhiteSpace(extractedPy))
                {
                    PythonRuntimeRootDir = Path.Combine(cacheRoot, "runtimes");
                    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PICHARBOR_PYTHON_RUNTIME_DIR")))
                    {
                        Environment.SetEnvironmentVariable("PICHARBOR_PYTHON_RUNTIME_DIR", PythonRuntimeRootDir);
                    }
                }
            }

            // 4. Headless login helpers (3 platforms)
            string sideBySideHelper = Path.Combine(AppContext.BaseDirectory, "login-helper");
            if (Directory.Exists(sideBySideHelper))
            {
                LoginHelperDir = sideBySideHelper;
            }
            else
            {
                LoginHelperDir = ExtractIfEmbedded(asm, LoginHelperResourceName, Path.Combine(cacheRoot, "login-helper"), makeExecutables: !OperatingSystem.IsWindows());
            }

            // 5. Web UI static assets (wwwroot + Gui WebAssets/gallery)
            string? exeDir = ResolveExecutableDirectory();
            string? sideBySideWwwRoot = ResolveSideBySideDirectory(
                exeDir,
                Path.Combine("wwwroot", "index.html"),
                "wwwroot");
            if (sideBySideWwwRoot is not null)
            {
                WwwRootDir = sideBySideWwwRoot;
            }
            else
            {
                WwwRootDir = ExtractIfEmbedded(asm, WwwRootResourceName, Path.Combine(cacheRoot, "wwwroot"), makeExecutables: false);
            }

            string? sideBySideGallery = ResolveSideBySideDirectory(
                exeDir,
                Path.Combine("WebAssets", "gallery", "sweet-album.js"),
                Path.Combine("WebAssets", "gallery"));
            if (sideBySideGallery is not null)
            {
                GalleryAssetsDir = sideBySideGallery;
            }
            else if (!string.IsNullOrWhiteSpace(WwwRootDir))
            {
                string extractedGallery = Path.Combine(WwwRootDir, "gallery-assets");
                GalleryAssetsDir = Directory.Exists(extractedGallery) ? extractedGallery : null;
            }
            else
            {
                GalleryAssetsDir = null;
            }
        }
    }

    private static string? ResolveExecutableDirectory()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return null;
        }

        string fileName = Path.GetFileNameWithoutExtension(processPath);
        if (fileName.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Path.GetDirectoryName(processPath);
    }

    private static string? ResolveSideBySideDirectory(string? exeDir, string sentinelRelativePath, string dirRelativePath)
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, sentinelRelativePath)))
        {
            return Path.Combine(AppContext.BaseDirectory, dirRelativePath);
        }

        if (!string.IsNullOrWhiteSpace(exeDir)
            && File.Exists(Path.Combine(exeDir, sentinelRelativePath)))
        {
            return Path.Combine(exeDir, dirRelativePath);
        }

        return null;
    }

    /// <summary>
    /// On Windows, extracts the embedded <c>PicHarbor.Vault.exe</c> on demand into <c>&lt;DataDir&gt;/runtime-cache/vault-service/</c>
    /// (unless a side-by-side <c>vault-service/PicHarbor.Vault.exe</c> exists for local debugging).
    /// </summary>
    public static string? EnsureVaultExecutableExtracted(string dataDir)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string sideBySide = Path.Combine(AppContext.BaseDirectory, "vault-service", "PicHarbor.Vault.exe");
        if (File.Exists(sideBySide))
        {
            VaultServiceDir = Path.GetDirectoryName(sideBySide);
            return sideBySide;
        }

        lock (Sync)
        {
            string targetDir = Path.Combine(Path.GetFullPath(dataDir), "runtime-cache", "vault-service");
            string? dir = ExtractIfEmbedded(typeof(EmbeddedBundleExtractor).Assembly, VaultResourceName, targetDir, makeExecutables: false);
            VaultServiceDir = dir;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                string exe = Path.Combine(dir, "PicHarbor.Vault.exe");
                if (File.Exists(exe))
                {
                    return exe;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Registers and starts the <c>PicHarborVault</c> Windows service using the extracted executable via UAC elevation.
    /// Callers must check if the service is already running first so existing installations are reused untouched.
    /// </summary>
    public static bool TryRegisterAndStartVaultServiceElevated(string vaultExePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(vaultExePath) || !File.Exists(vaultExePath))
        {
            return false;
        }

        try
        {
            string cmdArgs = $"/c sc.exe create PicHarborVault binPath= \"\\\"{vaultExePath}\\\" --service\" start= auto & sc.exe start PicHarborVault";
            using Process? proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmdArgs,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            proc?.WaitForExit(30_000);
            return proc is not null && proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static string ResolveCurrentRid()
    {
        if (OperatingSystem.IsWindows()) return "win-x64";
        if (OperatingSystem.IsMacOS()) return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        if (OperatingSystem.IsLinux()) return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
        return RuntimeInformation.RuntimeIdentifier;
    }

    internal static string? ExtractIfEmbedded(Assembly assembly, string resourceName, string targetDir, bool makeExecutables)
    {
        using Stream? resStream = assembly.GetManifestResourceStream(resourceName);
        if (resStream is null)
        {
            return Directory.Exists(targetDir) ? targetDir : null;
        }

        string shaHex = ComputeStreamSha256(resStream);
        resStream.Position = 0;

        string markerPath = Path.Combine(targetDir, ShaMarkerFileName);
        if (Directory.Exists(targetDir)
            && File.Exists(markerPath)
            && string.Equals(File.ReadAllText(markerPath).Trim(), shaHex, StringComparison.OrdinalIgnoreCase))
        {
            return targetDir;
        }

        string parentDir = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parentDir);
        string stagingDir = targetDir + ".staging." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stagingDir);

        try
        {
            using (var archive = new ZipArchive(resStream, ZipArchiveMode.Read, leaveOpen: true))
            {
                archive.ExtractToDirectory(stagingDir, overwriteFiles: true);
            }

            if (makeExecutables && !OperatingSystem.IsWindows())
            {
                ApplyUnixExecutableBits(stagingDir);
            }

            File.WriteAllText(Path.Combine(stagingDir, ShaMarkerFileName), shaHex);

            if (Directory.Exists(targetDir))
            {
                try { Directory.Delete(targetDir, recursive: true); } catch { }
            }

            Directory.Move(stagingDir, targetDir);
            return targetDir;
        }
        catch
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            return Directory.Exists(targetDir) ? targetDir : null;
        }
    }

    private static string ComputeStreamSha256(Stream stream)
    {
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void ApplyUnixExecutableBits(string dir)
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("ffmpeg", StringComparison.Ordinal)
                || name.StartsWith("python", StringComparison.Ordinal)
                || name.Equals("picharbor-login-helper", StringComparison.Ordinal))
            {
                try
                {
                    File.SetUnixFileMode(file,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch
                {
                }
            }
        }
    }
}
