using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using iMobileDevice;
using PicHarbor.Core.Errors;

namespace PicHarbor.Core.Platform;

/// <summary>Transport kind used to reach the host <c>usbmuxd</c> daemon.</summary>
public enum UsbmuxdEndpointKind
{
    /// <summary>Windows TCP loopback (<c>127.0.0.1:27015</c>).</summary>
    TcpLoopback,

    /// <summary>macOS / Linux Unix domain socket (<c>/var/run/usbmuxd</c>).</summary>
    UnixDomainSocket
}

/// <summary>Resolved host <c>usbmuxd</c> endpoint descriptor.</summary>
public sealed record UsbmuxdEndpointDescriptor(
    UsbmuxdEndpointKind Kind,
    string Address,
    int? Port = null);

/// <summary>
/// Platform abstraction for loading native <c>libimobiledevice</c> libraries and probing <c>usbmuxd</c>.
/// </summary>
public interface IIPhoneUsbPlatform
{
    /// <summary>Returns the <c>usbmuxd</c> endpoint descriptor for this platform.</summary>
    UsbmuxdEndpointDescriptor ResolveUsbmuxdEndpoint();

    /// <summary>Verifies that <c>usbmuxd</c> is reachable within <paramref name="timeout"/>.</summary>
    /// <exception cref="PreflightException">Thrown with an actionable message when unreachable.</exception>
    Task EnsureUsbmuxdReachableAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>Loads or registers the native <c>libimobiledevice</c> / <c>libplist</c> / <c>libusbmuxd</c> libraries.</summary>
    /// <exception cref="DeviceException">Thrown when native libraries cannot be loaded.</exception>
    void EnsureNativeLibrariesLoaded();
}

/// <summary>
/// Windows iPhone USB platform preserving byte-identical behavior: TCP <c>127.0.0.1:27015</c>
/// and bundled <c>iMobileDevice-net</c> <see cref="NativeLibraries.Load()"/>.
/// </summary>
public sealed class WindowsIPhoneUsbPlatform : IIPhoneUsbPlatform
{
    /// <summary>Loopback port the Apple usbmuxd service listens on on Windows.</summary>
    public const int UsbmuxdPort = 27015;

    private const string DriverServiceMessage =
        "iPhone driver service not running — open the Apple Devices app once, or install iTunes.";

    private static int nativeLoaded;

    /// <inheritdoc />
    public UsbmuxdEndpointDescriptor ResolveUsbmuxdEndpoint() =>
        new(UsbmuxdEndpointKind.TcpLoopback, IPAddress.Loopback.ToString(), UsbmuxdPort);

    /// <inheritdoc />
    public async Task EnsureUsbmuxdReachableAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, UsbmuxdPort, timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PreflightException(DriverServiceMessage);
        }
        catch (SocketException)
        {
            throw new PreflightException(DriverServiceMessage);
        }
    }

    /// <inheritdoc />
    public void EnsureNativeLibrariesLoaded()
    {
        if (Interlocked.Exchange(ref nativeLoaded, 1) == 1)
        {
            return;
        }

        try
        {
            NativeLibraries.Load();
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref nativeLoaded, 0);
            throw new DeviceException(
                "Failed to load the native iMobileDevice libraries. Ensure the application is running as " +
                "win-x64 with the bundled native DLLs present.", ex);
        }
    }
}

/// <summary>
/// macOS / Linux iPhone USB platform using Unix socket <c>/var/run/usbmuxd</c> and a
/// <see cref="NativeLibrary"/> resolver against system-installed <c>libimobiledevice</c>,
/// <c>libplist</c>, and <c>libusbmuxd</c>.
/// </summary>
public sealed class UnixIPhoneUsbPlatform : IIPhoneUsbPlatform
{
    /// <summary>Default Unix domain socket path for <c>usbmuxd</c> on macOS and Linux.</summary>
    public const string DefaultUnixSocketPath = "/var/run/usbmuxd";

    /// <summary>Optional environment override for the <c>usbmuxd</c> socket path.</summary>
    public const string SocketEnvVar = "USBMUXD_SOCKET_ADDRESS";

    /// <summary>Optional environment override for a directory containing native <c>libimobiledevice</c> libraries.</summary>
    public const string LibraryDirEnvVar = "PICHARBOR_LIBIMOBILEDEVICE_DIR";

    private static int resolverRegistered;

    private readonly string osPlatform;
    private readonly Func<string, string?> getEnv;
    private readonly Func<string, bool> fileExists;

    /// <summary>Creates a Unix iPhone USB platform using host OS defaults or injectable seams for unit tests.</summary>
    public UnixIPhoneUsbPlatform(
        string? osPlatform = null,
        Func<string, string?>? getEnv = null,
        Func<string, bool>? fileExists = null)
    {
        this.osPlatform = osPlatform ?? (OperatingSystem.IsMacOS() ? "macos" : "linux");
        this.getEnv = getEnv ?? Environment.GetEnvironmentVariable;
        this.fileExists = fileExists ?? File.Exists;
    }

    /// <inheritdoc />
    public UsbmuxdEndpointDescriptor ResolveUsbmuxdEndpoint()
    {
        string socketPath = ResolveUnixUsbmuxdPath(getEnv);
        return new UsbmuxdEndpointDescriptor(UsbmuxdEndpointKind.UnixDomainSocket, socketPath);
    }

    /// <inheritdoc />
    public async Task EnsureUsbmuxdReachableAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        string socketPath = ResolveUnixUsbmuxdPath(getEnv);
        if (!fileExists(socketPath))
        {
            throw new PreflightException(BuildMissingUsbmuxdMessage(osPlatform, socketPath));
        }

        try
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);

            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PreflightException(BuildMissingUsbmuxdMessage(osPlatform, socketPath));
        }
        catch (SocketException)
        {
            throw new PreflightException(BuildMissingUsbmuxdMessage(osPlatform, socketPath));
        }
    }

    /// <inheritdoc />
    public void EnsureNativeLibrariesLoaded()
    {
        if (Interlocked.CompareExchange(ref resolverRegistered, 1, 0) == 0)
        {
            Assembly targetAssembly = typeof(LibiMobileDevice).Assembly;
            NativeLibrary.SetDllImportResolver(targetAssembly, ResolveNativeLibrary);
        }

        // Verify libimobiledevice itself is loadable up front so callers get an actionable message.
        IntPtr handle = ResolveNativeLibrary("imobiledevice", typeof(LibiMobileDevice).Assembly, null);
        if (handle == IntPtr.Zero)
        {
            throw new DeviceException(BuildMissingLibraryMessage(osPlatform));
        }
    }

    /// <summary>Resolves the Unix socket path from <c>USBMUXD_SOCKET_ADDRESS</c> or <c>/var/run/usbmuxd</c>.</summary>
    public static string ResolveUnixUsbmuxdPath(Func<string, string?> getEnv)
    {
        string? raw = getEnv(SocketEnvVar);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultUnixSocketPath;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("UNIX:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[5..];
        }

        return string.IsNullOrWhiteSpace(trimmed) ? DefaultUnixSocketPath : trimmed;
    }

    /// <summary>
    /// Computes ordered candidate library paths/names for a requested <c>iMobileDevice-net</c> P/Invoke library name.
    /// </summary>
    public static IReadOnlyList<string> GetLibraryCandidates(
        string libraryName,
        string osPlatform,
        string? customDir,
        Func<string, bool> fileExists)
    {
        string normalized = libraryName.Trim().ToLowerInvariant();
        bool isMac = string.Equals(osPlatform, "macos", StringComparison.OrdinalIgnoreCase);

        string[] fileNames = normalized switch
        {
            "imobiledevice" or "libimobiledevice" => isMac
                ? ["libimobiledevice-1.0.6.dylib", "libimobiledevice-1.0.dylib", "libimobiledevice.dylib"]
                : ["libimobiledevice-1.0.so.6", "libimobiledevice.so.6", "libimobiledevice-1.0.so", "libimobiledevice.so"],
            "plist" or "libplist" => isMac
                ? ["libplist-2.0.4.dylib", "libplist-2.0.3.dylib", "libplist-2.0.dylib", "libplist.dylib"]
                : ["libplist-2.0.so.4", "libplist-2.0.so.3", "libplist-2.0.so", "libplist.so"],
            "usbmuxd" or "libusbmuxd" => isMac
                ? ["libusbmuxd-2.0.7.dylib", "libusbmuxd-2.0.6.dylib", "libusbmuxd-2.0.dylib", "libusbmuxd.dylib"]
                : ["libusbmuxd-2.0.so.7", "libusbmuxd-2.0.so.6", "libusbmuxd.so.6", "libusbmuxd-2.0.so"],
            _ => [libraryName]
        };

        var searchDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(customDir))
        {
            searchDirs.Add(customDir.Trim());
        }

        if (isMac)
        {
            searchDirs.Add("/opt/homebrew/lib");
            searchDirs.Add("/usr/local/lib");
        }
        else
        {
            searchDirs.Add("/usr/lib/x86_64-linux-gnu");
            searchDirs.Add("/usr/lib/aarch64-linux-gnu");
            searchDirs.Add("/usr/lib64");
            searchDirs.Add("/usr/lib");
            searchDirs.Add("/usr/local/lib");
        }

        var candidates = new List<string>();
        foreach (string dir in searchDirs)
        {
            foreach (string name in fileNames)
            {
                string full = Path.Combine(dir, name);
                if (fileExists(full))
                {
                    candidates.Add(full);
                }
            }
        }

        // Fall back to bare sonames/dylib names so the system loader can search LD_LIBRARY_PATH / dyld cache.
        candidates.AddRange(fileNames);
        return candidates;
    }

    private IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        IReadOnlyList<string> candidates = GetLibraryCandidates(
            libraryName,
            osPlatform,
            getEnv(LibraryDirEnvVar),
            fileExists);

        foreach (string candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static string BuildMissingUsbmuxdMessage(string osPlatform, string socketPath) =>
        string.Equals(osPlatform, "macos", StringComparison.OrdinalIgnoreCase)
            ? $"usbmuxd socket not reachable at '{socketPath}'. Connect an iPhone via USB or install/start usbmuxd (brew install libimobiledevice usbmuxd)."
            : $"usbmuxd socket not reachable at '{socketPath}'. Install and start usbmuxd (e.g. sudo apt install usbmuxd libimobiledevice6 && sudo systemctl start usbmuxd).";

    private static string BuildMissingLibraryMessage(string osPlatform) =>
        string.Equals(osPlatform, "macos", StringComparison.OrdinalIgnoreCase)
            ? "System libimobiledevice library not found. Install via Homebrew: brew install libimobiledevice libplist usbmuxd"
            : "System libimobiledevice library not found. Install via package manager (e.g. sudo apt install libimobiledevice6 libplist3 usbmuxd).";
}
