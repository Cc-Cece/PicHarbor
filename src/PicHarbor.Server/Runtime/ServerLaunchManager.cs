using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Runtime;

public sealed record ServerCliOptions(
    bool? Silent = null,
    bool? OpenBrowser = null,
    int? PortOverride = null,
    string? BindOverride = null,
    string? DataDirOverride = null,
    bool StopRequested = false,
    bool RestartRequested = false,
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
        bool restart = false;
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
            else if (arg.Equals("--restart", StringComparison.OrdinalIgnoreCase))
            {
                restart = true;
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
            RestartRequested: restart,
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

public sealed record PidRecord(
    int Pid,
    string Url,
    DateTimeOffset StartedAtUtc,
    string Version,
    int Port = 0,
    string? BindMode = null,
    string? DataDir = null,
    bool SilentMode = true,
    string? ExecutablePath = null,
    string[]? LaunchArgs = null);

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

    public static void WritePidFile(
        string dataDir,
        string url,
        int port = 0,
        string? bindMode = null,
        bool silentMode = true,
        string? executablePath = null,
        string[]? launchArgs = null)
    {
        Directory.CreateDirectory(dataDir);
        var rec = new PidRecord(
            Pid: Environment.ProcessId,
            Url: url,
            StartedAtUtc: DateTimeOffset.UtcNow,
            Version: GetCurrentVersionString(),
            Port: port,
            BindMode: bindMode,
            DataDir: dataDir,
            SilentMode: silentMode,
            ExecutablePath: executablePath ?? Environment.ProcessPath,
            LaunchArgs: launchArgs);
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

    public static string ResolveBrowserUrl(PidRecord record)
    {
        if (record.Port > 0 && (record.Url.Contains("0.0.0.0", StringComparison.Ordinal) || record.Url.Contains("[::]", StringComparison.Ordinal)))
        {
            return $"http://127.0.0.1:{record.Port}";
        }
        return record.Url.Replace("://0.0.0.0:", "://127.0.0.1:", StringComparison.Ordinal);
    }

    public const string PreProvisionPasswordEnvVar = "PICHARBOR_PASSWORD";

    /// <summary>
    /// Determines whether PicHarbor Server has completed initial setup.
    /// Explicit <see cref="ServerOnlySettings.SetupCompleted"/> always wins; for legacy installs
    /// or test/Docker configurations without that flag, having a valid password hash or preconfigured
    /// library roots counts as initialized so existing users are never disrupted on upgrade.
    /// </summary>
    public static bool IsInitialized(ServerOptions options, PersistedServerSettings persisted)
    {
        bool? flag = persisted.ServerOnly?.SetupCompleted;
        if (flag.HasValue)
        {
            return flag.Value;
        }

        return PasswordHasher.IsValidFormat(options.PasswordHash)
            || PasswordHasher.IsValidFormat(persisted.PasswordHash)
            || options.Libraries.Count > 0;
    }

    /// <summary>
    /// If <c>PICHARBOR_PASSWORD</c> is set in the environment and no password has been persisted yet,
    /// hashes and stores it in <paramref name="settingsStore"/> while preserving uninitialized wizard
    /// state (so the wizard's password step is skipped automatically). Never overwrites an existing password.
    /// </summary>
    public static bool TryApplyEnvPasswordPreProvision(
        ServerOptions options,
        ServerSettingsStore settingsStore,
        string? envPassword = null)
    {
        string? raw = envPassword ?? Environment.GetEnvironmentVariable(PreProvisionPasswordEnvVar);
        if (string.IsNullOrWhiteSpace(raw) || raw.Length < ServerPasswordStore.MinimumPasswordLength)
        {
            return false;
        }

        PersistedServerSettings snap = settingsStore.Snapshot();
        if (PasswordHasher.IsValidFormat(snap.PasswordHash) || PasswordHasher.IsValidFormat(options.PasswordHash))
        {
            return false;
        }

        bool wasInitialized = IsInitialized(options, snap);
        string hash = PasswordHasher.Hash(raw);
        settingsStore.Update(cur =>
        {
            if (PasswordHasher.IsValidFormat(cur.PasswordHash))
            {
                return cur;
            }

            ServerOnlySettings serverOnly = cur.ServerOnly ?? new ServerOnlySettings();
            if (!wasInitialized && !serverOnly.SetupCompleted.HasValue)
            {
                serverOnly = serverOnly with { SetupCompleted = false };
            }

            return cur with { PasswordHash = hash, ServerOnly = serverOnly };
        });
        return true;
    }

    public static IReadOnlyList<string> GetLocalLanAddresses()
    {
        var addresses = new List<string>();
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up
                    || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ua.Address))
                    {
                        continue;
                    }

                    string ip = ua.Address.ToString();
                    if (!ip.StartsWith("169.254.", StringComparison.Ordinal) && !addresses.Contains(ip, StringComparer.Ordinal))
                    {
                        addresses.Add(ip);
                    }
                }
            }
        }
        catch
        {
            // Best-effort LAN IP enumeration.
        }

        return addresses;
    }

    public static bool TryProbePortAvailable(int port, string bindMode, out string? error)
    {
        if (port is < 1 or > 65535)
        {
            error = "Port must be between 1 and 65535.";
            return false;
        }

        IPAddress addr = string.Equals(bindMode, ServerOptions.ModeServer, StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Any
            : IPAddress.Loopback;
        try
        {
            using var listener = new TcpListener(addr, port);
            listener.Start();
            listener.Stop();
            error = null;
            return true;
        }
        catch (SocketException ex)
        {
            error = $"Port {port} is already in use ({ex.SocketErrorCode}).";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Port {port} cannot be bound: {ex.Message}";
            return false;
        }
    }

    public static IReadOnlyList<string> BuildRestartLaunchArgs(
        PidRecord? existing,
        string dataDir,
        string[]? fallbackArgs = null,
        bool stripNetworkOverrides = false)
    {
        var result = new List<string>();
        string[] source = existing?.LaunchArgs is { Length: > 0 }
            ? existing.LaunchArgs
            : (fallbackArgs ?? []);

        bool hasPort = false;
        bool hasBind = false;
        bool hasDataDir = false;
        bool hasMode = false;
        bool hasBrowser = false;

        for (int i = 0; i < source.Length; i++)
        {
            string a = source[i];
            if (a.Equals("--restart", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--stop", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--status", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)
                || a.Equals("--daemon-child", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (stripNetworkOverrides)
            {
                if (a.Equals("--port", StringComparison.OrdinalIgnoreCase)
                    || a.Equals("--bind", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < source.Length) i++;
                    continue;
                }
                if (a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase)
                    || a.StartsWith("--bind=", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            if (a.Equals("--port", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
                hasPort = true;
            else if (a.Equals("--bind", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--bind=", StringComparison.OrdinalIgnoreCase))
                hasBind = true;
            else if (a.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
                hasDataDir = true;
            else if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("--console", StringComparison.OrdinalIgnoreCase))
                hasMode = true;
            else if (a.Equals("--browser", StringComparison.OrdinalIgnoreCase) || a.Equals("--no-browser", StringComparison.OrdinalIgnoreCase))
                hasBrowser = true;

            result.Add(a);
        }

        if (!stripNetworkOverrides && !hasPort && existing is { Port: > 0 })
        {
            result.Add("--port");
            result.Add(existing.Port.ToString());
        }

        if (!stripNetworkOverrides && !hasBind && !string.IsNullOrWhiteSpace(existing?.BindMode))
        {
            result.Add("--bind");
            result.Add(existing.BindMode);
        }

        string effectiveDataDir = !string.IsNullOrWhiteSpace(existing?.DataDir) ? existing.DataDir : dataDir;
        if (!hasDataDir && !string.IsNullOrWhiteSpace(effectiveDataDir))
        {
            result.Add("--data-dir");
            result.Add(effectiveDataDir);
        }

        if (!hasMode)
        {
            result.Add(existing is { SilentMode: false } ? "--console" : "--silent");
        }

        if (!hasBrowser)
        {
            result.Add("--no-browser");
        }

        result.Add("--daemon-child");
        return result;
    }

    public static (bool Ok, PidRecord? NewInstance, string Message) RestartRunningInstance(
        string dataDir,
        PidRecord? existing = null,
        string? currentExePath = null,
        string[]? fallbackArgs = null,
        int readyTimeoutMs = 12000)
    {
        existing ??= ReadRunningInstance(dataDir);
        int oldPid = existing?.Pid ?? 0;

        string? exeToLaunch = currentExePath;
        if (string.IsNullOrWhiteSpace(exeToLaunch) || !File.Exists(exeToLaunch))
        {
            exeToLaunch = existing?.ExecutablePath;
        }
        if (string.IsNullOrWhiteSpace(exeToLaunch) || !File.Exists(exeToLaunch))
        {
            return (false, null, "Unable to locate PicHarbor.Server executable to restart.");
        }

        IReadOnlyList<string> launchArgs = BuildRestartLaunchArgs(existing, dataDir, fallbackArgs);

        if (existing is not null)
        {
            TryStopRunningInstance(dataDir);
            Thread.Sleep(250);
        }

        try
        {
            bool isDotnetHost = Path.GetFileNameWithoutExtension(exeToLaunch).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
            var fullArgs = new List<string>();
            if (isDotnetHost)
            {
                string? entryDll = Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrWhiteSpace(entryDll) && File.Exists(entryDll))
                {
                    fullArgs.Add(entryDll);
                }
            }
            fullArgs.AddRange(launchArgs);

            if (OperatingSystem.IsWindows())
            {
                // UseShellExecute = true + Hidden detaches cleanly from parent stdout/stderr pipes so
                // scripts capturing `--restart` output never hang waiting on the background daemon.
                var psi = new ProcessStartInfo
                {
                    FileName = exeToLaunch,
                    Arguments = string.Join(" ", fullArgs.Select(QuoteWinArg)),
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exeToLaunch,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = false,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };
                foreach (string arg in fullArgs)
                {
                    psi.ArgumentList.Add(arg);
                }
                Process.Start(psi);
            }
        }
        catch (Exception ex)
        {
            return (false, null, $"Failed to start new PicHarbor.Server instance: {ex.Message}");
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < readyTimeoutMs)
        {
            PidRecord? current = ReadRunningInstance(dataDir);
            if (current is not null && current.Pid != oldPid)
            {
                return (true, current, $"PicHarbor.Server restarted (PID {current.Pid}, URL {current.Url}).");
            }
            Thread.Sleep(200);
        }

        return (false, null, "Timed out waiting for restarted PicHarbor.Server instance to become ready.");
    }

    private static string QuoteWinArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        if (!arg.Any(c => char.IsWhiteSpace(c) || c == '"')) return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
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
