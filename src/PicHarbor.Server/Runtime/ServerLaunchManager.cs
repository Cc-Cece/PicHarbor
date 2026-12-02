using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Runtime;

public sealed record ServerCliOptions(
    bool? Silent = null,
    bool? OpenBrowser = null,
    int? PortOverride = null,
    string? BindOverride = null,
    string? DataDirOverride = null,
    bool StopRequested = false,
    bool StatusRequested = false,
    bool Portable = false,
    bool IsAutostartLaunch = false,
    string? UpdatedFromVersion = null,
    bool IsDaemonChild = false)
{
    public static ServerCliOptions Parse(string[] args)
    {
        bool? silent = null;
        bool? openBrowser = null;
        int? port = null;
        string? bind = null;
        string? dataDir = null;
        bool stop = false;
        bool status = false;
        bool portable = false;
        bool autostart = false;
        string? updatedFrom = null;
        bool daemonChild = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--silent", StringComparison.OrdinalIgnoreCase))
            {
                silent = true;
            }
            else if (arg.Equals("--console", StringComparison.OrdinalIgnoreCase))
            {
                silent = false;
            }
            else if (arg.Equals("--browser", StringComparison.OrdinalIgnoreCase))
            {
                openBrowser = true;
            }
            else if (arg.Equals("--no-browser", StringComparison.OrdinalIgnoreCase))
            {
                openBrowser = false;
            }
            else if (arg.Equals("--stop", StringComparison.OrdinalIgnoreCase))
            {
                stop = true;
            }
            else if (arg.Equals("--status", StringComparison.OrdinalIgnoreCase))
            {
                status = true;
            }
            else if (arg.Equals("--portable", StringComparison.OrdinalIgnoreCase))
            {
                portable = true;
            }
            else if (arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase))
            {
                autostart = true;
                silent = true;
                openBrowser = false;
            }
            else if (arg.Equals("--daemon-child", StringComparison.OrdinalIgnoreCase))
            {
                daemonChild = true;
            }
            else if (TryReadValue(args, ref i, "--port", out string? portVal)
                && int.TryParse(portVal, out int parsedPort) && parsedPort is >= 1 and <= 65535)
            {
                port = parsedPort;
            }
            else if (TryReadValue(args, ref i, "--bind", out string? bindVal))
            {
                bind = bindVal;
            }
            else if (TryReadValue(args, ref i, "--data-dir", out string? dataDirVal))
            {
                dataDir = dataDirVal;
            }
            else if (TryReadValue(args, ref i, "--updated-from", out string? verVal))
            {
                updatedFrom = verVal;
            }
        }

        if (string.Equals(Environment.GetEnvironmentVariable("PICHARBOR_NO_BROWSER"), "1", StringComparison.Ordinal))
        {
            openBrowser = false;
        }

        return new ServerCliOptions(
            Silent: silent,
            OpenBrowser: openBrowser,
            PortOverride: port,
            BindOverride: bind,
            DataDirOverride: dataDir,
            StopRequested: stop,
            StatusRequested: status,
            Portable: portable,
            IsAutostartLaunch: autostart,
            UpdatedFromVersion: updatedFrom,
            IsDaemonChild: daemonChild);
    }

    public bool ResolveSilentMode(bool isDocker)
    {
        if (IsAutostartLaunch) return true;
        if (Silent.HasValue) return Silent.Value;
        return !isDocker;
    }

    public bool ResolveShouldOpenBrowser(bool isHeaded)
    {
        if (IsAutostartLaunch) return false;
        if (OpenBrowser.HasValue) return OpenBrowser.Value;
        return isHeaded;
    }

    public void ApplyRuntimeOverrides(ServerOptions options)
    {
        if (PortOverride.HasValue)
        {
            options.Port = PortOverride.Value;
        }

        if (!string.IsNullOrWhiteSpace(BindOverride))
        {
            string b = BindOverride.Trim();
            if (b.Equals("server", StringComparison.OrdinalIgnoreCase) || b == "0.0.0.0")
            {
                options.BindMode = ServerOptions.ModeServer;
            }
            else if (b.Equals("local", StringComparison.OrdinalIgnoreCase) || b == "127.0.0.1")
            {
                options.BindMode = ServerOptions.ModeLocal;
            }
        }

        if (!string.IsNullOrWhiteSpace(DataDirOverride))
        {
            options.DataDir = DataDirOverride.Trim();
        }
    }

    private static bool TryReadValue(string[] args, ref int index, string flag, out string? value)
    {
        string arg = args[index];
        if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Length)
            {
                value = args[++index];
                return true;
            }
            value = null;
            return false;
        }

        string prefix = flag + "=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg[prefix.Length..];
            return true;
        }

        value = null;
        return false;
    }
}

public sealed record PidRecord(int Pid, string Url, DateTimeOffset StartedAtUtc, string Version);

public sealed record AutostartStatus(
    bool Supported,
    bool Enabled,
    bool IsHeadless,
    bool IsDocker,
    string InstalledCopyPath,
    bool InstalledCopyExists,
    bool HasRollbackBackup,
    string CurrentVersion,
    string? SystemdUnitText);

public static class ServerLaunchManager
{
    public const string PidFileName = "picharbor-server.pid";
    public const string LogFileName = "picharbor-server.log";
    private const string WindowsRunRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsRunValueName = "PicHarborServer";

    public static bool IsDockerEnvironment() =>
        File.Exists("/.dockerenv")
        || string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);

    public static bool IsHeadedEnvironment()
    {
        if (IsDockerEnvironment())
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return Environment.UserInteractive;
        }

        if (OperatingSystem.IsLinux())
        {
            return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
                || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        }

        if (OperatingSystem.IsMacOS())
        {
            return string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SSH_CONNECTION"));
        }

        return false;
    }

    public static string GetCurrentVersionString()
    {
        Assembly asm = typeof(ServerLaunchManager).Assembly;
        Version? v = asm.GetName().Version;
        return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static string ResolveInstallDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "app");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "PicHarbor", "app");
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "picharbor", "app");
    }

    public static string ResolveInstalledExecutablePath()
    {
        string exeName = OperatingSystem.IsWindows() ? "PicHarbor.Server.exe" : "PicHarbor.Server";
        return Path.Combine(ResolveInstallDirectory(), exeName);
    }

    public static string ResolvePidFilePath(string dataDir) => Path.Combine(dataDir, PidFileName);
    public static string ResolveLogFilePath(string dataDir) => Path.Combine(dataDir, LogFileName);

    public static PidRecord? ReadRunningInstance(string dataDir)
    {
        string pidPath = ResolvePidFilePath(dataDir);
        if (!File.Exists(pidPath))
        {
            return null;
        }

        try
        {
            PidRecord? rec = JsonSerializer.Deserialize<PidRecord>(File.ReadAllText(pidPath));
            if (rec is null || rec.Pid <= 0)
            {
                return null;
            }

            using Process proc = Process.GetProcessById(rec.Pid);
            return proc.HasExited ? null : rec;
        }
        catch
        {
            return null;
        }
    }

    public static void WritePidFile(string dataDir, string url)
    {
        Directory.CreateDirectory(dataDir);
        var rec = new PidRecord(Environment.ProcessId, url, DateTimeOffset.UtcNow, GetCurrentVersionString());
        File.WriteAllText(ResolvePidFilePath(dataDir), JsonSerializer.Serialize(rec));
    }

    public static void RemovePidFile(string dataDir)
    {
        try
        {
            string pidPath = ResolvePidFilePath(dataDir);
            if (File.Exists(pidPath))
            {
                File.Delete(pidPath);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    public static bool TryStopRunningInstance(string dataDir, int waitMs = 5000)
    {
        PidRecord? running = ReadRunningInstance(dataDir);
        if (running is null)
        {
            RemovePidFile(dataDir);
            return false;
        }

        try
        {
            using Process proc = Process.GetProcessById(running.Pid);
            proc.Kill(entireProcessTree: true);
            proc.WaitForExit(waitMs);
        }
        catch
        {
            // Process may have already exited.
        }

        RemovePidFile(dataDir);
        return true;
    }

    public static AutostartStatus GetAutostartStatus(bool enabledInSettings)
    {
        bool isDocker = IsDockerEnvironment();
        bool isHeaded = IsHeadedEnvironment();
        string copyPath = ResolveInstalledExecutablePath();
        string bakPath = copyPath + ".bak";

        bool osRegistered = IsOsAutostartRegistered();
        string? systemdUnit = OperatingSystem.IsLinux() ? BuildSystemdUnitText(copyPath) : null;

        return new AutostartStatus(
            Supported: !isDocker && isHeaded,
            Enabled: enabledInSettings || osRegistered,
            IsHeadless: !isHeaded,
            IsDocker: isDocker,
            InstalledCopyPath: copyPath,
            InstalledCopyExists: File.Exists(copyPath),
            HasRollbackBackup: File.Exists(bakPath),
            CurrentVersion: GetCurrentVersionString(),
            SystemdUnitText: systemdUnit);
    }

    public static (bool Ok, string Message) SetAutostart(bool enable)
    {
        if (IsDockerEnvironment() || !IsHeadedEnvironment())
        {
            return (false, "Autostart install-copy is not supported in headless or Docker environments.");
        }

        string copyPath = ResolveInstalledExecutablePath();
        if (!enable)
        {
            UnregisterOsAutostart();
            // Do NOT delete the installed copy when disabling autostart.
            return (true, "Autostart disabled (installed copy retained).");
        }

        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
        {
            return (false, "Unable to locate current executable path.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(copyPath), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(copyPath))
                {
                    File.Copy(copyPath, copyPath + ".bak", overwrite: true);
                }

                File.Copy(currentExe, copyPath, overwrite: true);
            }

            RegisterOsAutostart(copyPath);
            return (true, $"Autostart enabled using {copyPath}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Ok, string Message) RollbackInstalledCopy(string dataDir)
    {
        string copyPath = ResolveInstalledExecutablePath();
        string bakPath = copyPath + ".bak";
        if (!File.Exists(bakPath))
        {
            return (false, "No previous backup (.bak) found.");
        }

        try
        {
            TryStopRunningInstance(dataDir);
            File.Copy(bakPath, copyPath, overwrite: true);
            return (true, "Restored previous executable version from .bak.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>
    /// Checks if the current entry executable is newer than the installed autostart copy.
    /// If so, stops the old copy, saves a .bak backup, overwrites with the new executable, and launches the new copy.
    /// </summary>
    public static bool TrySilentUpdateInstalledCopyIfNewer(string dataDir)
    {
        if (IsDockerEnvironment() || !IsHeadedEnvironment())
        {
            return false;
        }

        string? currentExe = Environment.ProcessPath;
        string copyPath = ResolveInstalledExecutablePath();
        if (string.IsNullOrWhiteSpace(currentExe)
            || !File.Exists(copyPath)
            || string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(copyPath), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            Version currentVer = ParseFileVersion(currentExe);
            Version installedVer = ParseFileVersion(copyPath);
            if (currentVer <= installedVer)
            {
                return false;
            }

            TryStopRunningInstance(dataDir);
            File.Copy(copyPath, copyPath + ".bak", overwrite: true);
            File.Copy(currentExe, copyPath, overwrite: true);

            Process.Start(new ProcessStartInfo
            {
                FileName = copyPath,
                Arguments = $"--silent --updated-from {installedVer}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildSystemdUnitText(string execPath) =>
        $"""
        [Unit]
        Description=PicHarbor Server
        After=network.target

        [Service]
        Type=simple
        ExecStart={execPath} --console --no-browser
        Restart=on-failure
        RestartSec=5

        [Install]
        WantedBy=multi-user.target
        """;

    public static void TryOpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", url);
            }
            else if (OperatingSystem.IsLinux())
            {
                Process.Start("xdg-open", url);
            }
        }
        catch
        {
            // Ignore browser launch errors.
        }
    }

    private static Version ParseFileVersion(string path)
    {
        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(fvi.FileVersion) && Version.TryParse(fvi.FileVersion, out Version? v))
            {
                return v;
            }
        }
        catch
        {
        }

        return new Version(0, 0, 0, 0);
    }

    private static bool IsOsAutostartRegistered()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(WindowsRunRegistryKey, writable: false);
                return key?.GetValue(WindowsRunValueName) is string s && !string.IsNullOrWhiteSpace(s);
            }

            if (OperatingSystem.IsMacOS())
            {
                string plist = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", "com.picharbor.server.plist");
                return File.Exists(plist);
            }

            if (OperatingSystem.IsLinux())
            {
                string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "autostart", "picharbor-server.desktop");
                return File.Exists(desktop);
            }
        }
        catch
        {
        }

        return false;
    }

    private static void RegisterOsAutostart(string copyPath)
    {
        if (OperatingSystem.IsWindows())
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(WindowsRunRegistryKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(WindowsRunRegistryKey);
            key?.SetValue(WindowsRunValueName, $"\"{copyPath}\" --silent --no-browser --autostart");
        }
        else if (OperatingSystem.IsMacOS())
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
            Directory.CreateDirectory(dir);
            string plist = Path.Combine(dir, "com.picharbor.server.plist");
            File.WriteAllText(plist, $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                  <key>Label</key><string>com.picharbor.server</string>
                  <key>ProgramArguments</key>
                  <array>
                    <string>{copyPath}</string>
                    <string>--silent</string>
                    <string>--no-browser</string>
                    <string>--autostart</string>
                  </array>
                  <key>RunAtLoad</key><true/>
                </dict>
                </plist>
                """);
        }
        else if (OperatingSystem.IsLinux())
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "autostart");
            Directory.CreateDirectory(dir);
            string desktop = Path.Combine(dir, "picharbor-server.desktop");
            File.WriteAllText(desktop, $"""
                [Desktop Entry]
                Type=Application
                Name=PicHarbor Server
                Exec="{copyPath}" --silent --no-browser --autostart
                X-GNOME-Autostart-enabled=true
                """);
        }
    }

    private static void UnregisterOsAutostart()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(WindowsRunRegistryKey, writable: true);
                key?.DeleteValue(WindowsRunValueName, throwOnMissingValue: false);
            }
            else if (OperatingSystem.IsMacOS())
            {
                string plist = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", "com.picharbor.server.plist");
                if (File.Exists(plist)) File.Delete(plist);
            }
            else if (OperatingSystem.IsLinux())
            {
                string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "autostart", "picharbor-server.desktop");
                if (File.Exists(desktop)) File.Delete(desktop);
            }
        }
        catch
        {
        }
    }
}
