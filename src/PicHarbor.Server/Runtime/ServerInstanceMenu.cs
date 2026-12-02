using System.Runtime.InteropServices;

namespace PicHarbor.Server.Runtime;

/// <summary>
/// Cross-platform interactive numeric terminal menu shown when PicHarbor.Server is launched
/// while another instance is already running for the same data directory.
/// Replaces the legacy Windows MessageBox so Windows, macOS, and Linux share one UX.
/// </summary>
public static class ServerInstanceMenu
{
    public static bool EnsureConsoleAttached()
    {
        if (!OperatingSystem.IsWindows())
        {
            return !Console.IsInputRedirected;
        }

        if (GetConsoleWindow() != nint.Zero)
        {
            return !Console.IsInputRedirected;
        }

        if (!AllocConsole())
        {
            return false;
        }

        try
        {
            var stdOut = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            var stdErr = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
            var stdIn = new StreamReader(Console.OpenStandardInput());
            Console.SetOut(stdOut);
            Console.SetError(stdErr);
            Console.SetIn(stdIn);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int RunInteractive(
        PidRecord existing,
        string dataDir,
        string? currentExePath = null,
        string[]? fallbackArgs = null,
        TextReader? input = null,
        TextWriter? output = null,
        Action<string>? openBrowser = null,
        Func<string, PidRecord?, string?, string[]?, (bool Ok, PidRecord? NewInstance, string Message)>? restartAction = null,
        Func<string, bool>? stopAction = null)
    {
        TextReader reader = input ?? Console.In;
        TextWriter writer = output ?? Console.Out;
        openBrowser ??= ServerLaunchManager.TryOpenBrowser;
        restartAction ??= (d, ex, exe, args) => ServerLaunchManager.RestartRunningInstance(d, ex, exe, args);
        stopAction ??= d => ServerLaunchManager.TryStopRunningInstance(d);

        string displayUrl = ServerLaunchManager.ResolveBrowserUrl(existing);
        bool cancelled = false;
        ConsoleCancelEventHandler? cancelHandler = null;
        if (input is null)
        {
            cancelHandler = (_, e) =>
            {
                e.Cancel = true;
                cancelled = true;
            };
            try { Console.CancelKeyPress += cancelHandler; } catch { }
        }

        try
        {
            writer.WriteLine();
            writer.WriteLine("PicHarbor Server 已在运行");
            writer.WriteLine($"  PID:  {existing.Pid}");
            writer.WriteLine($"  地址: {displayUrl}");
            writer.WriteLine();
            writer.WriteLine("  [1] 打开管理页面 (默认，直接回车)");
            writer.WriteLine("  [2] 重启服务");
            writer.WriteLine("  [3] 停止服务");
            writer.WriteLine("  [4] 退出（无操作）");
            writer.WriteLine();

            while (!cancelled)
            {
                writer.Write("请选择 [1-4] (默认 1): ");
                writer.Flush();

                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }

                if (cancelled || line is null)
                {
                    // EOF or Ctrl+C -> exit without action
                    writer.WriteLine();
                    return 0;
                }

                string choice = line.Trim();
                if (choice.Length == 0 || choice == "1")
                {
                    openBrowser(displayUrl);
                    writer.WriteLine($"已打开管理页面: {displayUrl}");
                    return 0;
                }

                if (choice == "2")
                {
                    writer.WriteLine("正在重启 PicHarbor Server...");
                    var (ok, newInst, msg) = restartAction(dataDir, existing, currentExePath, fallbackArgs);
                    writer.WriteLine(msg);
                    return ok && newInst is not null ? 0 : 1;
                }

                if (choice == "3")
                {
                    bool stopped = stopAction(dataDir);
                    writer.WriteLine(stopped ? "PicHarbor Server 已停止。" : "PicHarbor Server 未在运行。");
                    return 0;
                }

                if (choice == "4")
                {
                    return 0;
                }

                writer.WriteLine("无效选项，请输入 1、2、3 或 4（直接回车默认打开管理页面）。");
            }

            return 0;
        }
        finally
        {
            if (cancelHandler is not null)
            {
                try { Console.CancelKeyPress -= cancelHandler; } catch { }
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();
}
