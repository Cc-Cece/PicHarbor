namespace PicHarbor.Core.Platform;

/// <summary>
/// Central composition point for OS-specific platform services used by <c>PicHarbor.Core</c>.
/// Defaults automatically select the Windows or cross-platform implementation based on the host OS.
/// </summary>
public static class PlatformServices
{
    private static IRecycleBinService recycleBin = CreateDefaultRecycleBin();
    private static IUserDataProtector dataProtector = CreateDefaultDataProtector();
    private static IHostPowerProvider hostPower = CreateDefaultHostPower();
    private static IMachineIdentityProvider machineIdentity = CreateDefaultMachineIdentity();
    private static ISecureDirectoryEnforcer secureDirectory = CreateDefaultSecureDirectory();
    private static IPythonRuntimeProvider pythonRuntime = CreateDefaultPythonRuntime();
    private static IIPhoneUsbPlatform iphoneUsb = CreateDefaultIPhoneUsb();

    /// <summary>Gets or sets the active OS Recycle Bin / Trash service.</summary>
    public static IRecycleBinService RecycleBin
    {
        get => recycleBin;
        set => recycleBin = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active current-user data protector (DPAPI on Windows).</summary>
    public static IUserDataProtector DataProtector
    {
        get => dataProtector;
        set => dataProtector = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active host AC/battery power provider.</summary>
    public static IHostPowerProvider HostPower
    {
        get => hostPower;
        set => hostPower = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active machine-identity hash provider.</summary>
    public static IMachineIdentityProvider MachineIdentity
    {
        get => machineIdentity;
        set => machineIdentity = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active owner-only directory permission enforcer.</summary>
    public static ISecureDirectoryEnforcer SecureDirectory
    {
        get => secureDirectory;
        set => secureDirectory = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active private Python runtime provider.</summary>
    public static IPythonRuntimeProvider PythonRuntime
    {
        get => pythonRuntime;
        set => pythonRuntime = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Gets or sets the active iPhone USB native-library and usbmuxd platform adapter.</summary>
    public static IIPhoneUsbPlatform IPhoneUsb
    {
        get => iphoneUsb;
        set => iphoneUsb = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Restores all platform services to their OS-appropriate default implementations.</summary>
    public static void ResetDefaults()
    {
        recycleBin = CreateDefaultRecycleBin();
        dataProtector = CreateDefaultDataProtector();
        hostPower = CreateDefaultHostPower();
        machineIdentity = CreateDefaultMachineIdentity();
        secureDirectory = CreateDefaultSecureDirectory();
        pythonRuntime = CreateDefaultPythonRuntime();
        iphoneUsb = CreateDefaultIPhoneUsb();
    }

    private static IRecycleBinService CreateDefaultRecycleBin() =>
        OperatingSystem.IsWindows() ? new WindowsRecycleBinService() : new UnsupportedRecycleBinService();

    private static IUserDataProtector CreateDefaultDataProtector() =>
        OperatingSystem.IsWindows() ? new WindowsDpapiDataProtector() : new PassthroughUserDataProtector();

    private static IHostPowerProvider CreateDefaultHostPower() =>
        OperatingSystem.IsWindows() ? new WindowsHostPowerProvider() : new UnknownHostPowerProvider();

    private static IMachineIdentityProvider CreateDefaultMachineIdentity() =>
        OperatingSystem.IsWindows() ? new WindowsMachineIdentityProvider() : new UnixMachineIdentityProvider();

    private static ISecureDirectoryEnforcer CreateDefaultSecureDirectory() =>
        OperatingSystem.IsWindows() ? new WindowsSecureDirectoryEnforcer() : new UnixSecureDirectoryEnforcer();

    private static IPythonRuntimeProvider CreateDefaultPythonRuntime() =>
        OperatingSystem.IsWindows() ? new WindowsEmbeddedPythonRuntimeProvider() : new StandalonePythonRuntimeProvider();

    private static IIPhoneUsbPlatform CreateDefaultIPhoneUsb() =>
        OperatingSystem.IsWindows() ? new WindowsIPhoneUsbPlatform() : new UnixIPhoneUsbPlatform();
}
