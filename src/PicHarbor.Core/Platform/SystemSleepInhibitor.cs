#pragma warning disable CS1591
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Cross-platform, reference-counted sleep inhibitor used while active transfer tasks run.
/// - Windows: <c>SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)</c>
/// - macOS: <c>caffeinate -i -w &lt;pid&gt;</c>
/// - Linux: best-effort <c>systemd-inhibit</c>
/// </summary>
public static class SystemSleepInhibitor
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private static readonly object Gate = new();
    private static int activeCount;
    private static Process? helperProcess;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    public static IDisposable Acquire(bool enabled)
    {
        if (!enabled)
        {
            return NoOpDisposable.Instance;
        }

        lock (Gate)
        {
            activeCount++;
            if (activeCount == 1)
            {
                EnableInhibit();
            }
        }

        return new ReleaseHandle();
    }

    private static void Release()
    {
        lock (Gate)
        {
            if (activeCount <= 0) return;
            activeCount--;
            if (activeCount == 0)
            {
                DisableInhibit();
            }
        }
    }

    private static void EnableInhibit()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                SetThreadExecutionState(EsContinuous | EsSystemRequired);
            }
            else if (OperatingSystem.IsMacOS())
            {
                helperProcess = Process.Start(new ProcessStartInfo("/usr/bin/caffeinate")
                {
                    ArgumentList = { "-i", "-w", Environment.ProcessId.ToString() },
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            else if (OperatingSystem.IsLinux())
            {
                helperProcess = Process.Start(new ProcessStartInfo("systemd-inhibit")
                {
                    ArgumentList = { "--what=idle:sleep", "--who=PicHarbor", "--why=Active photo transfer", "sleep", "infinity" },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
            }
        }
        catch
        {
            // Best-effort sleep inhibition; never fail a transfer if OS tool is unavailable.
        }
    }

    private static void DisableInhibit()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                SetThreadExecutionState(EsContinuous);
            }
            else if (helperProcess is not null)
            {
                try
                {
                    if (!helperProcess.HasExited) helperProcess.Kill(entireProcessTree: true);
                }
                catch { }
                helperProcess.Dispose();
                helperProcess = null;
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class ReleaseHandle : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Release();
            }
        }
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }
}
