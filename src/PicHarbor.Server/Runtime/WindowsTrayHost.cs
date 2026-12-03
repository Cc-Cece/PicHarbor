using System.Runtime.InteropServices;

namespace PicHarbor.Server.Runtime;

/// <summary>
/// Minimal Windows system tray icon (Open Management Page / Restart Service / Stop Service) using pure Win32 P/Invoke
/// so PicHarbor.Server remains cross-platform net10.0 without WinForms/WPF dependencies.
/// </summary>
public sealed class WindowsTrayHost : IDisposable
{
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAY = WM_APP + 1;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_INFO = 0x00000001;
    private const uint MF_STRING = 0x00000000;
    private const uint TPM_BOTTOMALIGN = 0x0020;
    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint ID_OPEN = 1001;
    private const uint ID_RESTART = 1002;
    private const uint ID_STOP = 1003;

    private readonly string url;
    private readonly Action onStop;
    private readonly Action? onRestart;
    private readonly Action? onOpen;
    private readonly Func<bool>? isSetupIncomplete;
    private Thread? uiThread;
    private nint hwnd;
    private nint trayIconHandle;
    private bool ownsTrayIcon;
    private WndProcDelegate? wndProc;

    public WindowsTrayHost(
        string url,
        Action onStop,
        Action? onRestart = null,
        Func<bool>? isSetupIncomplete = null,
        Action? onOpen = null)
    {
        this.url = url;
        this.onStop = onStop;
        this.onRestart = onRestart;
        this.onOpen = onOpen;
        this.isSetupIncomplete = isSetupIncomplete;
    }

    public void Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        uiThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "PicHarborTrayThread"
        };
        uiThread.Start();
    }

    private void RunMessageLoop()
    {
        try
        {
            string clsName = "PicHarborServerTray_" + Environment.ProcessId;
            wndProc = WndProc;
            var wc = new WNDCLASS
            {
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                hInstance = GetModuleHandle(null),
                lpszClassName = clsName
            };
            RegisterClass(ref wc);

            hwnd = CreateWindowEx(0, clsName, "PicHarbor Server", 0, 0, 0, 0, 0, nint.Zero, nint.Zero, wc.hInstance, nint.Zero);
            if (hwnd == nint.Zero)
            {
                return;
            }

            trayIconHandle = ResolveAppIcon(out ownsTrayIcon);
            bool needsSetup = isSetupIncomplete?.Invoke() == true;
            var nid = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | (needsSetup ? NIF_INFO : 0u),
                uCallbackMessage = WM_TRAY,
                hIcon = trayIconHandle,
                szTip = needsSetup ? "PicHarbor Server（尚未完成设置）" : "PicHarbor Server",
                szInfo = needsSetup ? "PicHarbor 尚未完成设置，点击打开设置向导" : "",
                szInfoTitle = needsSetup ? "PicHarbor Server" : "",
                dwInfoFlags = needsSetup ? NIIF_INFO : 0u
            };
            Shell_NotifyIcon(NIM_ADD, ref nid);

            while (GetMessage(out MSG msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            Shell_NotifyIcon(NIM_DELETE, ref nid);
            if (ownsTrayIcon && trayIconHandle != nint.Zero)
            {
                DestroyIcon(trayIconHandle);
                trayIconHandle = nint.Zero;
            }
        }
        catch
        {
            // Tray is best-effort; server keeps running even if tray fails.
        }
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == WM_TRAY)
        {
            uint ev = (uint)lParam & 0xFFFF;
            if (ev == WM_LBUTTONDBLCLK || ev == NIN_BALLOONUSERCLICK)
            {
                OpenManagementUi();
            }
            else if (ev == WM_RBUTTONUP)
            {
                ShowContextMenu(hWnd);
            }

            return nint.Zero;
        }

        if (msg == WM_COMMAND)
        {
            uint cmd = (uint)wParam & 0xFFFF;
            if (cmd == ID_OPEN)
            {
                OpenManagementUi();
            }
            else if (cmd == ID_RESTART)
            {
                if (onRestart is not null)
                {
                    onRestart();
                }
                else
                {
                    onStop();
                }
                PostQuitMessage(0);
            }
            else if (cmd == ID_STOP)
            {
                onStop();
                PostQuitMessage(0);
            }

            return nint.Zero;
        }

        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return nint.Zero;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OpenManagementUi()
    {
        if (onOpen is not null)
        {
            onOpen();
        }
        else
        {
            ServerLaunchManager.TryOpenBrowser(url);
        }
    }

    private void ShowContextMenu(nint hWnd)
    {
        nint menu = CreatePopupMenu();
        if (menu == nint.Zero) return;
        try
        {
            bool needsSetup = isSetupIncomplete?.Invoke() == true;
            AppendMenu(menu, MF_STRING, ID_OPEN, needsSetup ? "打开设置向导" : "打开管理页面");
            AppendMenu(menu, MF_STRING, ID_RESTART, "重启服务");
            AppendMenu(menu, MF_STRING, ID_STOP, "停止服务");
            GetCursorPos(out POINT pt);
            SetForegroundWindow(hWnd);
            TrackPopupMenu(menu, TPM_LEFTALIGN | TPM_BOTTOMALIGN, pt.X, pt.Y, 0, hWnd, nint.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows() && hwnd != nint.Zero)
        {
            PostMessage(hwnd, WM_DESTROY, 0, 0);
            hwnd = nint.Zero;
        }
    }

    private static nint ResolveAppIcon(out bool ownsIcon)
    {
        ownsIcon = false;
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                nint[] small = new nint[1];
                if (ExtractIconEx(exe, 0, null, small, 1) > 0 && small[0] != nint.Zero)
                {
                    ownsIcon = true;
                    return small[0];
                }
            }
        }
        catch
        {
        }

        return LoadIcon(nint.Zero, (nint)32512); // IDI_APPLICATION fallback
    }

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS lpWndClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hWnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hWnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint LoadIcon(nint hInst, nint lpIconName);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint hMenu, uint uFlags, nuint uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint hMenu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] private static extern bool TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int reserved, nint hWnd, nint prcRect);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, nint[]? phiconLarge, nint[]? phiconSmall, uint nIcons);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
}
