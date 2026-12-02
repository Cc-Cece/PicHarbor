using System.Diagnostics;
using PicHarbor.Server;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;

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
bool shouldOpenBrowser = cli.ResolveShouldOpenBrowser(isHeaded);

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

    Console.WriteLine($"PicHarbor.Server is running (PID {running.Pid}, version {running.Version}, URL {running.Url}, started {running.StartedAtUtc:O}).");
    return 0;
}

if (cli.StopRequested)
{
    bool stopped = ServerLaunchManager.TryStopRunningInstance(dataDir);
    Console.WriteLine(stopped ? "PicHarbor.Server stopped." : "PicHarbor.Server is not running.");
    return 0;
}

// Entry-executable install-copy silent auto-update (skipped in --portable, headless, or Docker).
if (!cli.Portable && !cli.IsDaemonChild && ServerLaunchManager.TrySilentUpdateInstalledCopyIfNewer(dataDir))
{
    return 0;
}

// Check if an instance is already running.
if (!cli.IsDaemonChild)
{
    PidRecord? existing = ServerLaunchManager.ReadRunningInstance(dataDir);
    if (existing is not null)
    {
        if (isHeaded && OperatingSystem.IsWindows())
        {
            int choice = WindowsTrayHost.ShowAlreadyRunningPrompt(existing.Url, existing.Pid);
            if (choice == 6) // IDYES -> Open page
            {
                ServerLaunchManager.TryOpenBrowser(existing.Url);
            }
            else if (choice == 7) // IDNO -> Stop running instance
            {
                ServerLaunchManager.TryStopRunningInstance(dataDir);
            }
        }
        else
        {
            Console.WriteLine($"PicHarbor.Server is already running (PID {existing.Pid}, URL {existing.Url}). Use --stop to stop it.");
        }

        return 0;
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
    ServerLaunchManager.WritePidFile(options.ResolveDataDir(), listenUrl);
    Console.WriteLine($"[{DateTimeOffset.Now:O}] PicHarbor.Server ({options.BindMode}, {(silentMode ? "silent" : "console")}) listening on {listenUrl}");
    if (!string.IsNullOrWhiteSpace(cli.UpdatedFromVersion))
    {
        Console.WriteLine($"[{DateTimeOffset.Now:O}] Silently updated from {cli.UpdatedFromVersion} to {ServerLaunchManager.GetCurrentVersionString()}");
    }

    if (silentMode && isHeaded && OperatingSystem.IsWindows())
    {
        trayHost = new WindowsTrayHost(browserUrl, () => app.Lifetime.StopApplication());
        trayHost.Start();
    }

    if (shouldOpenBrowser)
    {
        ServerLaunchManager.TryOpenBrowser(browserUrl);
    }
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
finally
{
    trayHost?.Dispose();
    ServerLaunchManager.RemovePidFile(options.ResolveDataDir());
    logWriter?.Dispose();
}

return 0;
