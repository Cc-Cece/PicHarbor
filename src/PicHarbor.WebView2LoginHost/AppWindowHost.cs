using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PicHarbor.WebView2LoginHost;

internal static class AppWindowHost
{
    private const string WindowTitle = "PicHarbor";
    private const string AppUserAgentToken = "PicHarborApp/1.0";

    public static int Run(string[] args)
    {
        string url = GetOption(args, "--url") ?? "http://127.0.0.1:5080/";
        string dataDir = GetOption(args, "--data-dir")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "server");
        string? serverExe = GetOption(args, "--server-exe");
        string? serverArgsJson = GetOption(args, "--server-args");
        string lang = NormalizeLang(GetOption(args, "--lang") ?? CultureInfo.CurrentUICulture.Name);

        string[] serverArgs = ParseServerArgs(serverArgsJson);
        string mutexName = "Local\\PicHarborAppWindow_" + ComputeShortHash(Path.GetFullPath(dataDir).ToLowerInvariant());

        using var mutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out bool createdNew);
        if (!createdNew)
        {
            FocusExistingWindow();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        using var form = new AppWindowForm(url, dataDir, serverExe, serverArgs, lang);
        Application.Run(form);
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static string[] ParseServerArgs(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string ComputeShortHash(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes[..8]).ToLowerInvariant();
    }

    private static void FocusExistingWindow()
    {
        try
        {
            nint hwnd = FindWindow(null, WindowTitle);
            if (hwnd != nint.Zero)
            {
                ShowWindow(hwnd, 9 /* SW_RESTORE */);
                SetForegroundWindow(hwnd);
            }
        }
        catch
        {
        }
    }

    internal static string NormalizeLang(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "zh-CN";
        string s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith("en")) return "en-US";
        if (s.Contains("hk") || s.Contains("tw") || s.Contains("hant")) return "zh-HK";
        return "zh-CN";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    private sealed class WindowStateData
    {
        public int? X { get; set; }
        public int? Y { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public bool Maximized { get; set; }
        public bool SuppressClosePrompt { get; set; }
    }

    private sealed record UiStrings(
        string CloseTitle,
        string CloseBody,
        string CloseStopServerCheck,
        string CloseStopServerConfirmTitle,
        string CloseStopServerConfirmBody,
        string CloseDontAskAgain,
        string CloseConfirmBtn,
        string CancelBtn,
        string StoppedTitle,
        string StoppedBody,
        string StoppedRestartBtn,
        string StoppedRestarting);

    private static UiStrings GetStrings(string lang) => lang switch
    {
        "en-US" => new UiStrings(
            CloseTitle: "Close PicHarbor Window",
            CloseBody: "PicHarbor Server will continue running in the background so backups and sync are not interrupted.",
            CloseStopServerCheck: "Also stop background server",
            CloseStopServerConfirmTitle: "Confirm Stopping Background Server",
            CloseStopServerConfirmBody: "Stopping the background server will immediately interrupt active backups, sync tasks, and LAN access. Are you sure you want to enable this option?",
            CloseDontAskAgain: "Don't ask again (close window only)",
            CloseConfirmBtn: "Close Window",
            CancelBtn: "Cancel",
            StoppedTitle: "PicHarbor Server Stopped",
            StoppedBody: "The local PicHarbor background service is not running. Click below to start it again.",
            StoppedRestartBtn: "Restart Server",
            StoppedRestarting: "Starting PicHarbor Server, waiting to reconnect..."),
        "zh-HK" => new UiStrings(
            CloseTitle: "關閉 PicHarbor 視窗",
            CloseBody: "關閉視窗後，PicHarbor 背景服務會繼續執行，備份與同步唔會受影響。",
            CloseStopServerCheck: "同時關閉背景服務",
            CloseStopServerConfirmTitle: "確認關閉背景服務",
            CloseStopServerConfirmBody: "關閉背景服務會即時中斷進行中嘅備份、同步及區域網絡存取，確定要勾選「同時關閉背景服務」嗎？",
            CloseDontAskAgain: "唔再提示（下次直接關閉視窗）",
            CloseConfirmBtn: "關閉視窗",
            CancelBtn: "取消",
            StoppedTitle: "PicHarbor 服務已停止",
            StoppedBody: "本機 PicHarbor 背景服務目前已停止，點按下方按鈕即可重新啟動。",
            StoppedRestartBtn: "重新啟動服務",
            StoppedRestarting: "正在啟動服務，請稍候..."),
        _ => new UiStrings(
            CloseTitle: "关闭 PicHarbor 窗口",
            CloseBody: "关闭窗口后，PicHarbor 后台服务将继续运行，备份与同步不受影响。",
            CloseStopServerCheck: "同时关闭后台服务",
            CloseStopServerConfirmTitle: "确认关闭后台服务",
            CloseStopServerConfirmBody: "关闭后台服务会立即中断正在进行的备份、同步和局域网访问，确定要勾选「同时关闭后台服务」吗？",
            CloseDontAskAgain: "不再提示（下次直接关闭窗口）",
            CloseConfirmBtn: "关闭窗口",
            CancelBtn: "取消",
            StoppedTitle: "PicHarbor 服务已停止",
            StoppedBody: "本机 PicHarbor 后台服务当前未运行，点击下方按钮可重新启动。",
            StoppedRestartBtn: "重新启动服务",
            StoppedRestarting: "正在启动服务，请稍候...")
    };

    private sealed class AppWindowForm : Form
    {
        private readonly string targetUrl;
        private readonly Uri targetUri;
        private readonly string dataDir;
        private readonly string stateFilePath;
        private readonly string webViewUserDataDir;
        private readonly string? serverExe;
        private readonly string[] serverArgs;
        private readonly UiStrings strings;
        private readonly WebView2 webView;
        private readonly System.Windows.Forms.Timer reconnectTimer;
        private readonly HttpClient httpClient = new() { Timeout = TimeSpan.FromSeconds(2) };

        private WindowStateData state;
        private bool showingStoppedPage;
        private bool allowCloseWithoutPrompt;
        private bool coreReady;
        private bool isFullScreen;
        private FormBorderStyle savedBorderStyle = FormBorderStyle.Sizable;
        private FormWindowState savedWindowState = FormWindowState.Normal;
        private Rectangle savedBounds;

        public AppWindowForm(string url, string dataDir, string? serverExe, string[] serverArgs, string lang)
        {
            targetUrl = url;
            targetUri = new Uri(url);
            this.dataDir = dataDir;
            stateFilePath = Path.Combine(dataDir, "app-window-state.json");
            webViewUserDataDir = Path.Combine(dataDir, "webview2-app-data");
            this.serverExe = serverExe;
            this.serverArgs = serverArgs;
            strings = GetStrings(lang);
            state = LoadState();

            Text = WindowTitle;
            KeyPreview = true;
            MinimumSize = new Size(800, 560);
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    Icon = Icon.ExtractAssociatedIcon(exe);
                }
            }
            catch { }

            ApplySavedGeometry();

            webView = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(webView);

            reconnectTimer = new System.Windows.Forms.Timer { Interval = 1500 };
            reconnectTimer.Tick += async (_, _) => await CheckServerRecoveryAsync();

            Shown += OnFormShown;
            FormClosing += OnFormClosing;
            KeyDown += OnFormKeyDown;
        }

        private void ApplySavedGeometry()
        {
            Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
            int defaultW = Math.Clamp((int)(work.Width * 0.80), 960, 1440);
            int defaultH = Math.Clamp((int)(work.Height * 0.84), 640, 960);

            int w = state.Width is >= 800 and <= 3840 ? state.Width.Value : defaultW;
            int h = state.Height is >= 560 and <= 2160 ? state.Height.Value : defaultH;
            Size = new Size(w, h);

            if (state.X.HasValue && state.Y.HasValue)
            {
                var pt = new Point(state.X.Value, state.Y.Value);
                if (Screen.AllScreens.Any(s => s.WorkingArea.Contains(new Point(pt.X + 40, pt.Y + 40))))
                {
                    StartPosition = FormStartPosition.Manual;
                    Location = pt;
                }
                else
                {
                    StartPosition = FormStartPosition.CenterScreen;
                }
            }
            else
            {
                StartPosition = FormStartPosition.CenterScreen;
            }

            if (state.Maximized)
            {
                WindowState = FormWindowState.Maximized;
            }
        }

        private async void OnFormShown(object? sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(webViewUserDataDir);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: webViewUserDataDir);
                await webView.EnsureCoreWebView2Async(env);

                CoreWebView2 core = webView.CoreWebView2;
                coreReady = true;

                // Append PicHarborApp/1.0 UA token so Web UI hides PWA install prompts
                string baseUa = core.Settings.UserAgent ?? "";
                if (!baseUa.Contains(AppUserAgentToken, StringComparison.OrdinalIgnoreCase))
                {
                    core.Settings.UserAgent = $"{baseUa} {AppUserAgentToken}".Trim();
                }

                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.AreDevToolsEnabled = true;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = true;

                core.NavigationStarting += OnNavigationStarting;
                core.NewWindowRequested += OnNewWindowRequested;
                core.NavigationCompleted += OnNavigationCompleted;
                core.WebMessageReceived += OnWebMessageReceived;
                core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;

                core.Navigate(targetUrl);
            }
            catch
            {
                // Fallback to system browser if WebView2 init fails unexpectedly
                try { Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true }); } catch { }
                allowCloseWithoutPrompt = true;
                Close();
            }
        }

        private bool IsLocalManagementUrl(string rawUrl)
        {
            if (rawUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
                || rawUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || rawUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            return string.Equals(uri.Host, targetUri.Host, StringComparison.OrdinalIgnoreCase)
                && uri.Port == targetUri.Port;
        }

        private void OnContainsFullScreenElementChanged(object? sender, object e)
        {
            if (webView.CoreWebView2 is null)
            {
                return;
            }

            bool wantFullScreen = webView.CoreWebView2.ContainsFullScreenElement;
            if (wantFullScreen == isFullScreen)
            {
                return;
            }

            isFullScreen = wantFullScreen;
            if (wantFullScreen)
            {
                savedBorderStyle = FormBorderStyle;
                savedWindowState = WindowState;
                savedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;

                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
            }
            else
            {
                FormBorderStyle = savedBorderStyle;
                WindowState = savedWindowState;
                if (savedWindowState == FormWindowState.Normal && !savedBounds.IsEmpty)
                {
                    Bounds = savedBounds;
                }
            }
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!IsLocalManagementUrl(e.Uri))
            {
                e.Cancel = true;
                OpenExternalUrl(e.Uri);
            }
        }

        private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            if (IsLocalManagementUrl(e.Uri))
            {
                webView.CoreWebView2?.Navigate(e.Uri);
            }
            else
            {
                OpenExternalUrl(e.Uri);
            }
        }

        private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess && !showingStoppedPage)
            {
                ShowServerStoppedPage();
            }
            else if (e.IsSuccess && showingStoppedPage)
            {
                // Keep stopped page active until server health recovers
            }
        }

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg = e.TryGetWebMessageAsString();
            if (string.Equals(msg, "restart-server", StringComparison.OrdinalIgnoreCase))
            {
                TryStartServerProcess();
                reconnectTimer.Start();
            }
        }

        private void OnFormKeyDown(object? sender, KeyEventArgs e)
        {
            if (!coreReady) return;
            if (e.KeyCode == Keys.F5 || (e.Control && e.KeyCode == Keys.R))
            {
                e.Handled = true;
                if (showingStoppedPage)
                {
                    _ = CheckServerRecoveryAsync();
                }
                else
                {
                    webView.CoreWebView2.Reload();
                }
            }
            else if (e.Control && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add))
            {
                e.Handled = true;
                webView.ZoomFactor = Math.Min(3.0, webView.ZoomFactor + 0.1);
            }
            else if (e.Control && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract))
            {
                e.Handled = true;
                webView.ZoomFactor = Math.Max(0.5, webView.ZoomFactor - 0.1);
            }
            else if (e.Control && (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0))
            {
                e.Handled = true;
                webView.ZoomFactor = 1.0;
            }
        }

        private void ShowServerStoppedPage()
        {
            showingStoppedPage = true;
            reconnectTimer.Start();
            string html = BuildStoppedPageHtml(strings);
            webView.CoreWebView2?.NavigateToString(html);
        }

        private async Task CheckServerRecoveryAsync()
        {
            if (!showingStoppedPage || !coreReady) return;
            try
            {
                string healthUrl = $"{targetUri.Scheme}://{targetUri.Host}:{targetUri.Port}/api/auth/status";
                using HttpResponseMessage resp = await httpClient.GetAsync(healthUrl);
                if (resp.IsSuccessStatusCode)
                {
                    showingStoppedPage = false;
                    reconnectTimer.Stop();
                    webView.CoreWebView2?.Navigate(targetUrl);
                }
            }
            catch
            {
                // Still offline.
            }
        }

        private void TryStartServerProcess()
        {
            if (string.IsNullOrWhiteSpace(serverExe) || !File.Exists(serverExe)) return;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = serverExe,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                bool hasNoBrowser = false;
                foreach (string a in serverArgs)
                {
                    if (a.Equals("--no-browser", StringComparison.OrdinalIgnoreCase)) hasNoBrowser = true;
                    psi.ArgumentList.Add(a);
                }
                if (!hasNoBrowser) psi.ArgumentList.Add("--no-browser");
                Process.Start(psi);
            }
            catch
            {
            }
        }

        private void TryStopServerProcess()
        {
            if (!string.IsNullOrWhiteSpace(serverExe) && File.Exists(serverExe))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = serverExe,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("--stop");
                    psi.ArgumentList.Add("--data-dir");
                    psi.ArgumentList.Add(dataDir);
                    using Process? p = Process.Start(psi);
                    p?.WaitForExit(4000);
                    return;
                }
                catch
                {
                }
            }
        }

        private void OnFormClosing(object? sender, FormClosingEventArgs e)
        {
            SaveState();
            if (allowCloseWithoutPrompt || e.CloseReason is CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall)
            {
                return;
            }

            if (state.SuppressClosePrompt)
            {
                return;
            }

            var (confirmed, stopServer, dontAskAgain) = ShowClosePromptDialog();
            if (!confirmed)
            {
                e.Cancel = true;
                return;
            }

            if (dontAskAgain && !stopServer)
            {
                state.SuppressClosePrompt = true;
                SaveState();
            }

            if (stopServer)
            {
                TryStopServerProcess();
            }
        }

        private (bool Confirmed, bool StopServer, bool DontAskAgain) ShowClosePromptDialog()
        {
            using var dlg = new Form
            {
                Text = strings.CloseTitle,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(440, 210)
            };

            var lbl = new Label
            {
                Text = strings.CloseBody,
                Location = new Point(20, 18),
                Size = new Size(400, 48)
            };

            var chkStop = new CheckBox
            {
                Text = strings.CloseStopServerCheck,
                Location = new Point(20, 76),
                AutoSize = true
            };
            bool confirmingStop = false;
            chkStop.CheckedChanged += (_, _) =>
            {
                if (confirmingStop || !chkStop.Checked) return;
                confirmingStop = true;
                try
                {
                    DialogResult r = MessageBox.Show(
                        dlg,
                        strings.CloseStopServerConfirmBody,
                        strings.CloseStopServerConfirmTitle,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (r != DialogResult.Yes)
                    {
                        chkStop.Checked = false;
                    }
                }
                finally
                {
                    confirmingStop = false;
                }
            };

            var chkDontAsk = new CheckBox
            {
                Text = strings.CloseDontAskAgain,
                Location = new Point(20, 108),
                AutoSize = true
            };

            var btnClose = new Button
            {
                Text = strings.CloseConfirmBtn,
                DialogResult = DialogResult.OK,
                Location = new Point(220, 156),
                Size = new Size(100, 32)
            };
            var btnCancel = new Button
            {
                Text = strings.CancelBtn,
                DialogResult = DialogResult.Cancel,
                Location = new Point(328, 156),
                Size = new Size(92, 32)
            };

            dlg.Controls.AddRange([lbl, chkStop, chkDontAsk, btnClose, btnCancel]);
            dlg.AcceptButton = btnClose;
            dlg.CancelButton = btnCancel;

            DialogResult res = dlg.ShowDialog(this);
            return (res == DialogResult.OK, chkStop.Checked, chkDontAsk.Checked);
        }

        private WindowStateData LoadState()
        {
            try
            {
                if (File.Exists(stateFilePath))
                {
                    return JsonSerializer.Deserialize<WindowStateData>(File.ReadAllText(stateFilePath)) ?? new WindowStateData();
                }
            }
            catch { }
            return new WindowStateData();
        }

        private void SaveState()
        {
            try
            {
                Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                state.X = bounds.X;
                state.Y = bounds.Y;
                state.Width = bounds.Width;
                state.Height = bounds.Height;
                state.Maximized = WindowState == FormWindowState.Maximized;

                Directory.CreateDirectory(dataDir);
                File.WriteAllText(stateFilePath, JsonSerializer.Serialize(state));
            }
            catch { }
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
            }
            catch { }
        }

        private static string BuildStoppedPageHtml(UiStrings s) => $$"""
            <!doctype html>
            <html>
            <head>
              <meta charset="utf-8" />
              <title>PicHarbor</title>
              <style>
                body { margin:0; font-family: "Segoe UI", system-ui, sans-serif; background:#0f172a; color:#f1f5f9; display:flex; align-items:center; justify-content:center; height:100vh; }
                .card { background:#1e293b; border:1px solid #334155; border-radius:12px; padding:32px; max-width:420px; text-align:center; box-shadow:0 12px 32px rgba(0,0,0,.35); }
                h2 { margin:0 0 12px; font-size:20px; }
                p { margin:0 0 24px; color:#94a3b8; font-size:14px; line-height:1.6; }
                button { background:#2563eb; color:#fff; border:none; border-radius:8px; padding:10px 22px; font-size:14px; font-weight:600; cursor:pointer; }
                button:hover { background:#1d4ed8; }
                button:disabled { opacity:.6; cursor:default; }
              </style>
            </head>
            <body>
              <div class="card">
                <h2>{{System.Net.WebUtility.HtmlEncode(s.StoppedTitle)}}</h2>
                <p id="msg">{{System.Net.WebUtility.HtmlEncode(s.StoppedBody)}}</p>
                <button id="btn" type="button">{{System.Net.WebUtility.HtmlEncode(s.StoppedRestartBtn)}}</button>
              </div>
              <script>
                document.getElementById('btn').addEventListener('click', function() {
                  this.disabled = true;
                  document.getElementById('msg').textContent = {{JsonSerializer.Serialize(s.StoppedRestarting)}};
                  if (window.chrome && window.chrome.webview) {
                    window.chrome.webview.postMessage('restart-server');
                  }
                });
              </script>
            </body>
            </html>
            """;
    }
}
