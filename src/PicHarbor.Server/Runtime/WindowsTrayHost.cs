using System.Runtime.InteropServices;

namespace PicHarbor.Server.Runtime;

/// <summary>
/// Minimal Windows system tray icon (Open PicHarbor / Exit) and already-running dialog using pure Win32 P/Invoke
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
    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint MF_STRING = 0x00000000;
    private const uint TPM_BOTTOMALIGN = 0x0020;
    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint ID_OPEN = 1001;
    private const uint ID_EXIT = 1002;

    private readonly string url;
    private readonly Action onExit;
    private Thread? uiThread;
    private nint hwnd;
    private WndProcDelegate? wndProc;

    public WindowsTrayHost(string url, Action onExit)
    {
        this.url = url;
        this.onExit = onExit;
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

            var nid = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAY,
                hIcon = LoadIcon(nint.Zero, (nint)32512), // IDI_APPLICATION
                szTip = "PicHarbor Server"
            };
            Shell_NotifyIcon(NIM_ADD, ref nid);

            while (GetMessage(out MSG msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            Shell_NotifyIcon(NIM_DELETE, ref nid);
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
            if (ev == WM_LBUTTONDBLCLK)
            {
                ServerLaunchManager.TryOpenBrowser(url);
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
                ServerLaunchManager.TryOpenBrowser(url);
            }
            else if (cmd == ID_EXIT)
            {
                onExit();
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

    private static void ShowContextMenu(nint hWnd)
    {
        nint menu = CreatePopupMenu();
        if (menu == nint.Zero) return;
        try
        {
            AppendMenu(menu, MF_STRING, ID_OPEN, "打开 PicHarbor");
            AppendMenu(menu, MF_STRING, ID_EXIT, "退出");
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

    /// <summary>
    /// Shows a native Windows dialog when PicHarbor.Server is already running:
    /// Yes = Open Page, No = Stop Running Instance, Cancel = Do Nothing.
    /// </summary>
    public static int ShowAlreadyRunningPrompt(string url, int pid)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 2; // Cancel
        }

        const uint MB_YESNOCANCEL = 0x00000003;
        const uint MB_ICONINFORMATION = 0x00000040;
        string body = $"PicHarbor Server 已在运行中 (PID {pid})\n地址：{url}\n\n[是] 打开管理页面\n[否] 停止当前实例\n[取消] 无操作";
        return MessageBox(nint.Zero, body, "PicHarbor Server", MB_YESNOCANCEL | MB_ICONINFORMATION);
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(nint hWnd, string text, string caption, uint type);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
}
