using System.Runtime.InteropServices;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Resolved metadata for a private Python interpreter runtime.
/// </summary>
/// <param name="ExecutablePath">Absolute path to the Python interpreter executable (<c>python.exe</c> or <c>bin/python3</c>).</param>
/// <param name="RuntimeDirectory">Root directory containing the extracted runtime.</param>
/// <param name="RuntimeIdentifier">Canonical .NET RID for this runtime (e.g. <c>win-x64</c>, <c>osx-arm64</c>, <c>linux-x64</c>).</param>
/// <param name="PlatformName">Normalized platform token (<c>windows</c>, <c>macos</c>, or <c>linux</c>).</param>
/// <param name="IsIsolatedRuntime">True when the interpreter is private/isolated rather than a system PATH Python.</param>
public sealed record PythonRuntimeDescriptor(
    string ExecutablePath,
    string RuntimeDirectory,
    string RuntimeIdentifier,
    string PlatformName,
    bool IsIsolatedRuntime);

/// <summary>
/// Platform abstraction for provisioning and locating PicHarbor's private Python runtime.
/// Shaped so Stage 2 can plug in per-RID <c>python-build-standalone</c> archives without modifying callers.
/// </summary>
public interface IPythonRuntimeProvider
{
    /// <summary>Gets the normalized platform token (<c>windows</c>, <c>macos</c>, <c>linux</c>).</summary>
    string PlatformName { get; }

    /// <summary>Gets the canonical .NET Runtime Identifier targeted by this provider.</summary>
    string RuntimeIdentifier { get; }

    /// <summary>Gets a value indicating whether a bundled private Python runtime is available on this platform.</summary>
    bool IsSupported { get; }

    /// <summary>
    /// Ensures the private Python runtime is extracted and verified, returning its descriptor.
    /// </summary>
    /// <param name="runtimeRootDirectory">Optional override for the runtime extraction root directory.</param>
    /// <returns>The verified <see cref="PythonRuntimeDescriptor"/>.</returns>
    PythonRuntimeDescriptor EnsureRuntime(string? runtimeRootDirectory = null);

    /// <summary>
    /// Ensures the private Python runtime is available and returns the executable path.
    /// </summary>
    /// <param name="runtimeRootDirectory">Optional override for the runtime extraction root directory.</param>
    /// <returns>Absolute path to the Python interpreter executable.</returns>
    string LocatePythonExecutable(string? runtimeRootDirectory = null) =>
        EnsureRuntime(runtimeRootDirectory).ExecutablePath;
}

/// <summary>
/// Resolves canonical platform and Runtime Identifier tokens across Windows, macOS, and Linux.
/// </summary>
public static class PythonRuntimePlatform
{
    /// <summary>Gets the normalized platform token for the current host OS.</summary>
    public static string CurrentPlatformName =>
        OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsMacOS() ? "macos" :
        OperatingSystem.IsLinux() ? "linux" :
        "unknown";

    /// <summary>Gets the canonical .NET RID (e.g. <c>win-x64</c>, <c>osx-arm64</c>, <c>linux-x64</c>) for the current host.</summary>
    public static string CurrentRuntimeIdentifier
    {
        get
        {
            string os = OperatingSystem.IsWindows() ? "win" :
                OperatingSystem.IsMacOS() ? "osx" :
                OperatingSystem.IsLinux() ? "linux" :
                "unknown";
            string arch = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            };
            return $"{os}-{arch}";
        }
    }
}

/// <summary>
/// Stage-1 non-Windows placeholder until Stage 2 plugs in per-RID <c>python-build-standalone</c> packaging.
/// </summary>
public sealed class UnsupportedPythonRuntimeProvider : IPythonRuntimeProvider
{
    /// <inheritdoc />
    public string PlatformName => PythonRuntimePlatform.CurrentPlatformName;

    /// <inheritdoc />
    public string RuntimeIdentifier => PythonRuntimePlatform.CurrentRuntimeIdentifier;

    /// <inheritdoc />
    public bool IsSupported => false;

    /// <inheritdoc />
    public PythonRuntimeDescriptor EnsureRuntime(string? runtimeRootDirectory = null)
    {
        throw new PlatformNotSupportedException(
            $"No bundled Python runtime is packaged for RID '{RuntimeIdentifier}' in Stage 1. " +
            "Per-RID python-build-standalone packaging is scheduled for Stage 2.");
    }
}
