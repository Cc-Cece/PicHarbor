using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PicHarbor.WebView2LoginHost;

internal static class Program
{
    private const string EmbeddedSetupUrl = "https://accounts.google.com/EmbeddedSetup";

    [STAThread]
    private static int Main(string[] args)
    {
        string? userDataDir = GetOption(args, "--user-data-dir");
        string? outputFile = GetOption(args, "--output-file");
        string? proxyArg = GetOption(args, "--proxy-arg");
        string? readyFile = GetOption(args, "--ready-file");

        if (string.IsNullOrWhiteSpace(userDataDir) || string.IsNullOrWhiteSpace(outputFile))
        {
            return 1;
        }

        ApplicationConfiguration.Initialize();
        using var form = new GoogleWebView2LoginForm(userDataDir, proxyArg, readyFile);
        Application.Run(form);

        if (!string.IsNullOrWhiteSpace(form.ExtractedToken))
        {
            WriteResult(outputFile, new LoginHostResult(true, form.ExtractedToken, null, null));
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(form.ErrorCode))
        {
            WriteResult(outputFile, new LoginHostResult(false, null, form.ErrorCode, form.ErrorMessage));
            return 1;
        }

        WriteResult(outputFile, new LoginHostResult(false, null, "BROWSER_LOGIN_CANCELLED", "Login window closed before Google sign-in completed."));
        return 2;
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

    private static void WriteResult(string path, LoginHostResult result)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(result, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            });
            File.WriteAllText(path, json);
        }
        catch
        {
            // Best-effort result handoff.
        }
    }

    private sealed record LoginHostResult(
        bool Ok,
        string? OAuthToken,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed class GoogleWebView2LoginForm : Form
    {
        private static readonly Regex OAuthTokenUrlRegex = new(@"[?&#]oauth_token=([^&]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly string userDataDir;
        private readonly string? proxyArg;
        private readonly string? readyFile;
        private readonly WebView2 webView;
        private readonly Label statusLabel;
        private System.Windows.Forms.Timer? pollTimer;
        private bool isCompleted;

        public string? ExtractedToken { get; private set; }
        public string? ErrorCode { get; private set; }
        public string? ErrorMessage { get; private set; }

        public GoogleWebView2LoginForm(string userDataDir, string? proxyArg, string? readyFile)
        {
            this.userDataDir = userDataDir;
            this.proxyArg = proxyArg;
            this.readyFile = readyFile;

            Text = "PicHarbor - Google Sign-in";
            Rectangle workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 900);
            Width = Math.Min(680, Math.Max(540, workArea.Width - 40));
            Height = Math.Min(800, Math.Max(640, workArea.Height - 40));
            MinimumSize = new Size(Math.Min(540, Width), Math.Min(640, Height));
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = true;
            MaximizeBox = true;

            statusLabel = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 26,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 10, 0),
                BackColor = Color.FromArgb(245, 247, 250),
                ForeColor = Color.FromArgb(71, 85, 105),
                Text = "Loading Google sign-in..."
            };

            webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

            Controls.Add(webView);
            Controls.Add(statusLabel);

            Shown += OnFormShown;
            FormClosed += OnFormClosed;
        }

        private async void OnFormShown(object? sender, EventArgs e)
        {
            Activate();
            try
            {
                Directory.CreateDirectory(userDataDir);

                CoreWebView2EnvironmentOptions? options = null;
                if (!string.IsNullOrWhiteSpace(proxyArg))
                {
                    options = new CoreWebView2EnvironmentOptions
                    {
                        AdditionalBrowserArguments = proxyArg
                    };
                }

                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, userDataDir, options);
                await webView.EnsureCoreWebView2Async(env);

                // Strip WebView2 token from User-Agent so Google does not reject the embedded browser.
                string currentUa = webView.CoreWebView2.Settings.UserAgent;
                if (!string.IsNullOrEmpty(currentUa))
                {
                    webView.CoreWebView2.Settings.UserAgent = Regex.Replace(currentUa, @"\s*WebView2/\S+", "");
                }

                await DeleteExistingOAuthTokenAsync();

                webView.CoreWebView2.WebResourceResponseReceived += CoreWebView2_WebResourceResponseReceived;
                webView.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;
                webView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
                webView.SourceChanged += WebView_SourceChanged;

                pollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
                pollTimer.Tick += PollTimer_Tick;
                pollTimer.Start();

                SignalReady();
                statusLabel.Text = "Waiting for Google sign-in...";
                webView.CoreWebView2.Navigate(EmbeddedSetupUrl);
            }
            catch (WebView2RuntimeNotFoundException ex)
            {
                ErrorCode = "WEBVIEW2_UNAVAILABLE";
                ErrorMessage = ex.Message;
                Close();
            }
            catch (Exception ex)
            {
                ErrorCode = "WEBVIEW2_INIT_FAILED";
                ErrorMessage = ex.Message;
                Close();
            }
        }

        private void SignalReady()
        {
            if (string.IsNullOrWhiteSpace(readyFile))
            {
                return;
            }

            try
            {
                File.WriteAllText(readyFile, "ready");
            }
            catch
            {
                // Best-effort readiness signal.
            }
        }

        private async Task DeleteExistingOAuthTokenAsync()
        {
            if (webView.CoreWebView2 is null)
            {
                return;
            }

            try
            {
                var cookies = await webView.CoreWebView2.CookieManager.GetCookiesAsync("");
                foreach (CoreWebView2Cookie cookie in cookies)
                {
                    if (string.Equals(cookie.Name, "oauth_token", StringComparison.OrdinalIgnoreCase))
                    {
                        webView.CoreWebView2.CookieManager.DeleteCookie(cookie);
                    }
                }
            }
            catch
            {
                // Ignore stale cookie cleanup errors.
            }
        }

        private async void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (isCompleted || string.IsNullOrEmpty(e.Uri))
            {
                return;
            }

            if (IsGoogleBlockedUrl(e.Uri))
            {
                FailAndClose("BROWSER_LOGIN_BLOCKED_BY_GOOGLE", "Google rejected sign-in in the embedded browser window.");
                return;
            }

            string? token = ExtractTokenFromUri(e.Uri);
            if (!string.IsNullOrEmpty(token))
            {
                e.Cancel = true;
                await CompleteWithTokenAsync(token);
            }
        }

        private async void CoreWebView2_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (isCompleted)
            {
                return;
            }

            try
            {
                if (e.Response?.Headers?.Contains("Set-Cookie") == true)
                {
                    string? setCookie = e.Response.Headers.GetHeader("Set-Cookie");
                    if (setCookie is not null && setCookie.Contains("oauth_token", StringComparison.OrdinalIgnoreCase))
                    {
                        await CheckCookiesAndCompleteAsync();
                    }
                }
            }
            catch
            {
                // Ignore transient header inspection errors.
            }
        }

        private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (isCompleted)
            {
                return;
            }

            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                statusLabel.ForeColor = Color.FromArgb(185, 28, 28);
                statusLabel.Text = $"Navigation failed: {e.WebErrorStatus}";
            }

            await CheckCookiesAndCompleteAsync();
        }

        private async void WebView_SourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
        {
            if (isCompleted)
            {
                return;
            }

            string? uri = webView.Source?.ToString();
            if (!string.IsNullOrEmpty(uri))
            {
                if (IsGoogleBlockedUrl(uri))
                {
                    FailAndClose("BROWSER_LOGIN_BLOCKED_BY_GOOGLE", "Google rejected sign-in in the embedded browser window.");
                    return;
                }

                string? token = ExtractTokenFromUri(uri);
                if (!string.IsNullOrEmpty(token))
                {
                    await CompleteWithTokenAsync(token);
                    return;
                }
            }

            await CheckCookiesAndCompleteAsync();
        }

        private async void PollTimer_Tick(object? sender, EventArgs e)
        {
            if (isCompleted)
            {
                return;
            }

            await CheckCookiesAndCompleteAsync();
        }

        private async Task CheckCookiesAndCompleteAsync()
        {
            if (isCompleted || webView.CoreWebView2 is null)
            {
                return;
            }

            try
            {
                string? token = await FindOAuthTokenCookieAsync("")
                    ?? await FindOAuthTokenCookieAsync("https://accounts.google.com");

                if (!string.IsNullOrWhiteSpace(token))
                {
                    await CompleteWithTokenAsync(token);
                }
            }
            catch
            {
                // Ignore transient cookie query errors.
            }
        }

        private async Task<string?> FindOAuthTokenCookieAsync(string uri)
        {
            if (webView.CoreWebView2 is null)
            {
                return null;
            }

            var cookies = await webView.CoreWebView2.CookieManager.GetCookiesAsync(uri);
            foreach (CoreWebView2Cookie cookie in cookies)
            {
                if (string.Equals(cookie.Name, "oauth_token", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(cookie.Value))
                {
                    return cookie.Value.Trim();
                }
            }

            return null;
        }

        private async Task CompleteWithTokenAsync(string token)
        {
            if (isCompleted)
            {
                return;
            }

            isCompleted = true;
            pollTimer?.Stop();
            ExtractedToken = token.Trim();
            statusLabel.ForeColor = Color.FromArgb(21, 128, 61);
            statusLabel.Text = "Sign-in captured. Closing...";
            await Task.Delay(300);
            Close();
        }

        private void FailAndClose(string code, string message)
        {
            if (isCompleted)
            {
                return;
            }

            isCompleted = true;
            pollTimer?.Stop();
            ErrorCode = code;
            ErrorMessage = message;
            Close();
        }

        private static bool IsGoogleBlockedUrl(string uri) =>
            uri.Contains("deniedsigninrejected", StringComparison.OrdinalIgnoreCase)
            || uri.Contains("/signin/rejected", StringComparison.OrdinalIgnoreCase);

        private static string? ExtractTokenFromUri(string uri)
        {
            Match match = OAuthTokenUrlRegex.Match(uri);
            if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
            {
                return Uri.UnescapeDataString(match.Groups[1].Value);
            }

            return null;
        }

        private void OnFormClosed(object? sender, FormClosedEventArgs e)
        {
            pollTimer?.Stop();
            pollTimer?.Dispose();
            try
            {
                webView.Dispose();
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}
