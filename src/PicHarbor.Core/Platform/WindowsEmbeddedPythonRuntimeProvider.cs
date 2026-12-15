using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using PicHarbor.Core.GooglePhotos;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows embedded CPython runtime provider backed by the <c>python_runtime.zip</c> manifest resource.
/// Preserves hash-verified extraction and <c>._pth</c> isolation (never resolves Python from PATH).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEmbeddedPythonRuntimeProvider : IPythonRuntimeProvider
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <inheritdoc />
    public string PlatformName => "windows";

    /// <inheritdoc />
    public string RuntimeIdentifier => PythonRuntimePlatform.CurrentRuntimeIdentifier;

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public PythonRuntimeDescriptor EnsureRuntime(string? runtimeRootDirectory = null)
    {
        byte[] bundleBytes = ReadEmbeddedBytes("python_runtime.zip")
            ?? throw new FileNotFoundException("未找到内置 Python 运行时。请重新安装 PicHarbor。", "python_runtime.zip");

        string versionMarker = Convert.ToHexString(SHA256.HashData(bundleBytes));
        string pythonDir = string.IsNullOrWhiteSpace(runtimeRootDirectory)
            ? GooglePhotosSyncEngine.PythonDirectory
            : runtimeRootDirectory;
        string pythonExe = Path.Combine(pythonDir, "python.exe");
        string markerFile = Path.Combine(pythonDir, "python_runtime_version.txt");

        if (File.Exists(pythonExe)
            && File.Exists(markerFile)
            && string.Equals(File.ReadAllText(markerFile).Trim(), versionMarker, StringComparison.OrdinalIgnoreCase))
        {
            return new PythonRuntimeDescriptor(pythonExe, pythonDir, RuntimeIdentifier, PlatformName, IsIsolatedRuntime: true);
        }

        string staging = pythonDir + ".new";
        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            Directory.CreateDirectory(staging);
            ExtractZip(bundleBytes, staging);
            File.WriteAllText(Path.Combine(staging, "python_runtime_version.txt"), versionMarker, Utf8NoBom);

            if (Directory.Exists(pythonDir))
            {
                string backup = pythonDir + ".old";
                if (Directory.Exists(backup))
                {
                    Directory.Delete(backup, recursive: true);
                }

                Directory.Move(pythonDir, backup);
                try
                {
                    Directory.Move(staging, pythonDir);
                    Directory.Delete(backup, recursive: true);
                }
                catch
                {
                    if (!Directory.Exists(pythonDir) && Directory.Exists(backup))
                    {
                        Directory.Move(backup, pythonDir);
                    }

                    throw;
                }
            }
            else
            {
                Directory.Move(staging, pythonDir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("内置 Python 正在使用，请结束正在进行的 Google 相册任务后重试。", ex);
        }

        if (!File.Exists(pythonExe))
        {
            throw new FileNotFoundException("内置 Python 运行时解压失败。", pythonExe);
        }

        return new PythonRuntimeDescriptor(pythonExe, pythonDir, RuntimeIdentifier, PlatformName, IsIsolatedRuntime: true);
    }

    private static byte[]? ReadEmbeddedBytes(string logicalName)
    {
        var assembly = typeof(GooglePhotosSyncEngine).Assembly;
        Stream? resourceStream = assembly.GetManifestResourceStream(logicalName);
        if (resourceStream is null)
        {
            string? resName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(logicalName, StringComparison.OrdinalIgnoreCase));
            if (resName is not null)
            {
                resourceStream = assembly.GetManifestResourceStream(resName);
            }
        }

        if (resourceStream is null)
        {
            return null;
        }

        using (resourceStream)
        using (var ms = new MemoryStream())
        {
            resourceStream.CopyTo(ms);
            return ms.ToArray();
        }
    }

    private static void ExtractZip(byte[] zipBytes, string destination)
    {
        string root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string relative = entry.FullName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relative))
            {
                continue;
            }

            string target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("内置 Python 运行时包含非法路径。");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }
}
