using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Connections;
using PicHarbor.Server;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;

if (PasswordHashCli.IsRequested(args))
{
    return PasswordHashCli.Run(
        Console.In,
        Console.Out,
        Console.Error,
        Environment.GetEnvironmentVariable(PasswordHashCli.PasswordEnvVar));
}

ServerCliOptions cli = ServerCliOptions.Parse(args);
bool isDocker = ServerLaunchManager.IsDockerEnvironment();
bool isHeaded = ServerLaunchManager.IsHeadedEnvironment();
bool silentMode = cli.ResolveSilentMode(isDocker);

// Resolve runtime DataDir for PID/status/stop/log handling without mutating persisted settings.
var previewOptions = new ServerOptions();
cli.ApplyRuntimeOverrides(previewOptions);
string dataDir = previewOptions.ResolveDataDir();

if (cli.StatusRequested)
{
    PidRecord? running = ServerLaunchManager.ReadRunningInstance(dataDir);
    if (running is null)
    {
        Console.WriteLine("PicHarbor.Server is not running.");
        return 1;
    }

    var statusSettingsStore = new ServerSettingsStore(previewOptions);
    bool statusInitialized = ServerLaunchManager.IsInitialized(previewOptions, statusSettingsStore.Snapshot());
    string setupSuffix = statusInitialized ? "" : " [setup-required]";
    Console.WriteLine($"PicHarbor.Server is running (PID {running.Pid}, version {running.Version}, URL {running.Url}, started {running.StartedAtUtc:O}).{setupSuffix}");
    return 0;
}

if (cli.StopRequested)
{
    bool stopped = ServerLaunchManager.TryStopRunningInstance(dataDir);
    Console.WriteLine(stopped ? "PicHarbor.Server stopped." : "PicHarbor.Server is not running.");
    return 0;
}

if (cli.RestartRequested)
{
    var (ok, _, msg) = ServerLaunchManager.RestartRunningInstance(
        dataDir,
        existing: null,
        currentExePath: Environment.ProcessPath,
        fallbackArgs: args);
    Console.WriteLine(msg);
    return ok ? 0 : 1;
}

// Entry-executable install-copy silent auto-update (skipped in --portable, headless, or Docker).
if (!cli.Portable && !cli.IsDaemonChild && ServerLaunchManager.TrySilentUpdateInstalledCopyIfNewer(dataDir))
{
    return 0;
}

// Check if an instance is already running: simplify second launch to silent open according to LaunchMode.
if (!cli.IsDaemonChild)
{
    PidRecord? existing = ServerLaunchManager.ReadRunningInstance(dataDir);
    if (existing is not null)
    {
        EmbeddedBundleExtractor.EnsureExtracted(dataDir);
        var existingSettings = new ServerSettingsStore(previewOptions).Snapshot();
        return ServerLaunchManager.HandleSecondInstance(
            existing,
            dataDir,
            cli,
            existingSettings.ServerOnly?.LaunchMode,
            isHeaded,
            output: Console.Out,
            language: CultureInfo.CurrentUICulture.Name);
    }
}

// If silent mode is requested and we are the foreground launcher (not already detached child),
// re-spawn detached with --daemon-child so the terminal returns immediately.
if (silentMode && !cli.IsDaemonChild && !isDocker)
{
    string? exePath = Environment.ProcessPath;
    if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
        && !Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
    {
        var childArgs = new List<string>(args) { "--daemon-child" };
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };
        foreach (string a in childArgs)
        {
            psi.ArgumentList.Add(a);
        }

        Process.Start(psi);
        return 0;
    }
}

// In silent mode, redirect stdout/stderr to the data directory log file.
StreamWriter? logWriter = null;
if (silentMode && !isDocker)
{
    try
    {
        Directory.CreateDirectory(dataDir);
        string logPath = ServerLaunchManager.ResolveLogFilePath(dataDir);
        var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        logWriter = new StreamWriter(fs) { AutoFlush = true };
        Console.SetOut(logWriter);
        Console.SetError(logWriter);
    }
    catch
    {
        // Continue even if log redirection fails.
    }
}

WebApplication app = PicHarborServerApp.Build(
    args,
    configureOptions: opts => cli.ApplyRuntimeOverrides(opts));
ServerOptions options = app.Services.GetRequiredService<ServerOptions>();
string listenUrl = $"http://{options.ResolveBindHost()}:{options.Port}";
string browserUrl = options.IsWideBind ? $"http://127.0.0.1:{options.Port}" : listenUrl;

WindowsTrayHost? trayHost = null;

app.Lifetime.ApplicationStarted.Register(() =>
{
    ServerLaunchManager.WritePidFile(
        options.ResolveDataDir(),
        listenUrl,
        port: options.Port,
        bindMode: options.BindMode,
        silentMode: silentMode,
        executablePath: Environment.ProcessPath,
        launchArgs: args);
    ServerSettingsStore settingsStore = app.Services.GetRequiredService<ServerSettingsStore>();
    ServerLaunchRuntimeState launchState = app.Services.GetRequiredService<ServerLaunchRuntimeState>();
    PersistedServerSettings persistedSnap = settingsStore.Snapshot();
    bool isInitialized = ServerLaunchManager.IsInitialized(options, persistedSnap);
    Console.WriteLine($"[{DateTimeOffset.Now:O}] PicHarbor.Server ({options.BindMode}, {(silentMode ? "silent" : "console")}) listening on {listenUrl}");
    if (!isHeaded)
    {
        Console.WriteLine($"[{DateTimeOffset.Now:O}] Headless session detected (Docker/SSH/Session 0/no DISPLAY); skipping automatic UI window launch.");
    }
    if (!isInitialized)
    {
        IReadOnlyList<string> lanIps = ServerLaunchManager.GetLocalLanAddresses();
        Console.WriteLine($"[{DateTimeOffset.Now:O}] PicHarbor.Server 尚未完成初始设置，请打开设置向导: {browserUrl}");
        foreach (string ip in lanIps)
        {
            Console.WriteLine($"[{DateTimeOffset.Now:O}]   局域网向导地址: http://{ip}:{options.Port}/");
        }
    }
    if (!string.IsNullOrWhiteSpace(cli.UpdatedFromVersion))
    {
        Console.WriteLine($"[{DateTimeOffset.Now:O}] Silently updated from {cli.UpdatedFromVersion} to {ServerLaunchManager.GetCurrentVersionString()}");
    }

    void OpenUiUsingCurrentSettings(ServerCliOptions openCli)
    {
        string? savedMode = settingsStore.Snapshot().ServerOnly?.LaunchMode;
        PidRecord? rec = ServerLaunchManager.ReadRunningInstance(options.ResolveDataDir());
        IReadOnlyList<string> restartArgs = ServerLaunchManager.BuildRestartLaunchArgs(rec, options.ResolveDataDir(), args);
        var (_, decision) = ServerLaunchManager.TryOpenUi(
            browserUrl,
            options.ResolveDataDir(),
            openCli,
            savedMode,
            isHeaded,
            serverExePath: Environment.ProcessPath,
            serverRestartArgs: restartArgs,
            language: CultureInfo.CurrentUICulture.Name);
        launchState.LastDecision = decision;
        if (decision.FellBackToBrowser)
        {
            Console.WriteLine($"[{DateTimeOffset.Now:O}] App window unavailable ({decision.FallbackReason}); fell back to system browser.");
        }
    }

    if (silentMode && isHeaded && OperatingSystem.IsWindows())
    {
        trayHost = new WindowsTrayHost(
            browserUrl,
            onStop: () => app.Lifetime.StopApplication(),
            onRestart: () =>
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    PidRecord? rec = ServerLaunchManager.ReadRunningInstance(options.ResolveDataDir());
                    IReadOnlyList<string> restartArgs = ServerLaunchManager.BuildRestartLaunchArgs(rec, options.ResolveDataDir(), args);
                    app.Lifetime.ApplicationStopped.Register(() =>
                    {
                        try
                        {
                            var psi = new ProcessStartInfo
                            {
                                FileName = exe,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            foreach (string a in restartArgs) psi.ArgumentList.Add(a);
                            Process.Start(psi);
                        }
                        catch
                        {
                        }
                    });
                }
                app.Lifetime.StopApplication();
            },
            isSetupIncomplete: () => !ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot()),
            onOpen: () => OpenUiUsingCurrentSettings(new ServerCliOptions()));
        trayHost.Start();
    }

    OpenUiUsingCurrentSettings(cli);
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    trayHost?.Dispose();
    ServerLaunchManager.RemovePidFile(options.ResolveDataDir());
});

try
{
    app.Run();
}
catch (Exception ex) when (IsAddressInUseException(ex))
{
    string msg = $"PicHarbor.Server 无法启动：端口 {options.Port} ({options.ResolveBindHost()}) 已被占用。请在「设置 → 服务器 → 网络与监听」中更换端口，或使用 --port <端口> 启动。";
    Console.Error.WriteLine($"[{DateTimeOffset.Now:O}] {msg}");
    NotifyPortInUseIfHeaded(msg, isHeaded, silentMode);
    return 2;
}
finally
{
    trayHost?.Dispose();
    ServerLaunchManager.RemovePidFile(options.ResolveDataDir());
    logWriter?.Dispose();
}

return 0;

static bool IsAddressInUseException(Exception? ex)
{
    for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
    {
        if (cur is AddressInUseException)
        {
            return true;
        }
        if (cur is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
        {
            return true;
        }
    }
    return false;
}

static void NotifyPortInUseIfHeaded(string message, bool isHeaded, bool silentMode)
{
    if (!isHeaded) return;
    try
    {
        if (OperatingSystem.IsMacOS())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "osascript",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add("on run argv\ndisplay alert \"PicHarbor Server 启动失败\" message (item 1 of argv) as critical\nend run");
            psi.ArgumentList.Add(message);
            using Process? p = Process.Start(psi);
            p?.WaitForExit(15_000);
        }
        else if (OperatingSystem.IsWindows() && silentMode)
        {
            ShowWindowsErrorMessageBox("PicHarbor Server 启动失败", message);
        }
    }
    catch
    {
        // Best-effort user notification; error is already written to log/stderr.
    }
}

static void ShowWindowsErrorMessageBox(string title, string message)
{
    if (OperatingSystem.IsWindows())
    {
        NativeMessageBox.MessageBoxW(nint.Zero, message, title, 0x00000010u /* MB_ICONERROR */);
    }
}

internal static partial class NativeMessageBox
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int MessageBoxW(nint hWnd, string lpText, string lpCaption, uint uType);
}
