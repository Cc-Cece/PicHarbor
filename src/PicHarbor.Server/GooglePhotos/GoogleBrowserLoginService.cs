using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.GooglePhotos;

public static class GoogleLoginMethods
{
    public const string Browser = "browser";
    public const string WebView2 = "webview2";

    public static string Normalize(string? raw) =>
        string.Equals(raw?.Trim(), WebView2, StringComparison.OrdinalIgnoreCase)
            ? WebView2
            : Browser;
}

public sealed class GoogleBrowserLoginException : Exception
{
    public string ErrorCode { get; }

    public GoogleBrowserLoginException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }
}

public sealed record GoogleBrowserLoginStatus(
    string State,
    string? Email = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? FinishedAt = null,
    string? Method = null);

public interface IGoogleBrowserEnvironment
{
    bool IsNoBrowserEnvSet();
    bool HasDesktopDisplay();
    string? FindChromiumExecutable();
    string ResolveTempProfileParentDir();
}

public interface IGoogleBrowserTokenCapturer
{
    Task<string?> CaptureOAuthTokenAsync(
        string browserExecutablePath,
        string? proxy,
        string tempProfileDir,
        Action onWindowReady,
        CancellationToken ct);
}

public sealed class DefaultGoogleBrowserEnvironment : IGoogleBrowserEnvironment
{
    public bool IsNoBrowserEnvSet()
    {
        string? raw = Environment.GetEnvironmentVariable("PICHARBOR_NO_BROWSER");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        return trimmed == "1"
            || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    public bool HasDesktopDisplay()
    {
        if (OperatingSystem.IsLinux())
        {
            return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
                || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        }

        return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    }

    public string ResolveTempProfileParentDir()
    {
        if (OperatingSystem.IsLinux())
        {
            string? xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            if (!string.IsNullOrWhiteSpace(xdgCache))
            {
                return Path.Combine(xdgCache, "picharbor");
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                return Path.Combine(home, ".cache", "picharbor");
            }
        }

        return Path.Combine(Path.GetTempPath(), "picharbor");
    }

    public string? FindChromiumExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            return FindFirstExisting(GetWindowsCandidates())
                ?? FindInPath(["msedge.exe", "chrome.exe", "brave.exe", "chromium.exe"]);
        }

        if (OperatingSystem.IsMacOS())
        {
            return FindFirstExisting(GetMacOsCandidates())
                ?? FindInPath(["google-chrome", "chromium", "microsoft-edge", "brave-browser"]);
        }

        if (OperatingSystem.IsLinux())
        {
            string[] names =
            [
                "google-chrome",
                "google-chrome-stable",
                "microsoft-edge",
                "microsoft-edge-stable",
                "chromium",
                "chromium-browser",
                "brave-browser"
            ];

            string? fromPath = FindInPath(names);
            if (fromPath is not null)
            {
                return fromPath;
            }

            string[] extraDirs = ["/usr/bin", "/usr/local/bin", "/snap/bin", "/var/lib/flatpak/exports/bin"];
            foreach (string dir in extraDirs)
            {
                foreach (string name in names)
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetWindowsCandidates()
    {
        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        ];

        string[] relPaths =
        [
            Path.Combine("Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine("Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine("BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            Path.Combine("Chromium", "Application", "chrome.exe")
        ];

        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            foreach (string rel in relPaths)
            {
                yield return Path.Combine(root, rel);
            }
        }
    }

    private static IEnumerable<string> GetMacOsCandidates()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] bases = string.IsNullOrWhiteSpace(home)
            ? ["/Applications"]
            : ["/Applications", Path.Combine(home, "Applications")];

        string[] bundles =
        [
            "Google Chrome.app/Contents/MacOS/Google Chrome",
            "Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
            "Brave Browser.app/Contents/MacOS/Brave Browser",
            "Chromium.app/Contents/MacOS/Chromium"
        ];

        foreach (string baseDir in bases)
        {
            foreach (string bundle in bundles)
            {
                yield return Path.Combine(baseDir, bundle);
            }
        }
    }

    private static string? FindFirstExisting(IEnumerable<string> candidates)
    {
        foreach (string path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static string? FindInPath(IEnumerable<string> executableNames)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        string[] dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string name in executableNames)
        {
            foreach (string dir in dirs)
            {
                string full = Path.Combine(dir, name);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }
}

/// <summary>
/// Launches a host Chromium-family browser with a fresh temporary profile and reads the plaintext
/// <c>oauth_token</c> cookie over local Chrome DevTools Protocol (CDP), then closes the browser.
/// </summary>
public sealed class CdpChromiumBrowserTokenCapturer : IGoogleBrowserTokenCapturer
{
    private static readonly TimeSpan DevToolsPortTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LoginSessionTimeout = TimeSpan.FromMinutes(5);
    private static readonly Regex OAuthTokenUrlRegex = new(@"[?&#]oauth_token=([^&]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<string?> CaptureOAuthTokenAsync(
        string browserExecutablePath,
        string? proxy,
        string tempProfileDir,
        Action onWindowReady,
        CancellationToken ct)
    {
        Directory.CreateDirectory(tempProfileDir);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tempProfileDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var psi = new ProcessStartInfo
        {
            FileName = browserExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = false
        };

        // Keep genuine browser fingerprint: never pass --enable-automation or --headless.
        psi.ArgumentList.Add($"--user-data-dir={tempProfileDir}");
        psi.ArgumentList.Add("--remote-debugging-port=0");
        psi.ArgumentList.Add($"--app={GooglePhotosCredentialStore.EmbeddedSetupUrl}");
        psi.ArgumentList.Add("--window-size=480,720");
        psi.ArgumentList.Add("--no-first-run");
        psi.ArgumentList.Add("--no-default-browser-check");

        string proxyArg = GooglePhotosSyncEngine.BuildWebView2ProxyArguments(proxy);
        if (!string.IsNullOrWhiteSpace(proxyArg))
        {
            psi.ArgumentList.Add(proxyArg);
        }

        using Process? process = Process.Start(psi);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to launch Chromium browser process.");
        }

        using var httpHandler = new HttpClientHandler { UseProxy = false };
        using var http = new HttpClient(httpHandler) { Timeout = TimeSpan.FromSeconds(3) };

        try
        {
            (int port, Uri browserWsUri) = await WaitForDevToolsEndpointAsync(process, tempProfileDir, ct).ConfigureAwait(false);
            var listUri = new Uri($"http://127.0.0.1:{port}/json/list");
            onWindowReady();

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sessionCts.CancelAfter(LoginSessionTimeout);

            bool hasSeenSignInFlow = false;
            var lastCookieCheck = DateTimeOffset.MinValue;

            while (!sessionCts.Token.IsCancellationRequested && !process.HasExited)
            {
                List<string> urls = await FetchTargetUrlsAsync(http, listUri, sessionCts.Token).ConfigureAwait(false);

                foreach (string url in urls)
                {
                    if (IsGoogleBlockedUrl(url))
                    {
                        throw new GoogleBrowserLoginException(
                            "BROWSER_LOGIN_BLOCKED_BY_GOOGLE",
                            "Google rejected sign-in in this browser window.");
                    }

                    Match match = OAuthTokenUrlRegex.Match(url);
                    if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
                    {
                        await TryCloseBrowserOneShotAsync(browserWsUri).ConfigureAwait(false);
                        return Uri.UnescapeDataString(match.Groups[1].Value);
                    }

                    if (IsSignInFlowUrl(url))
                    {
                        hasSeenSignInFlow = true;
                    }
                }

                bool reachedCompletion = urls.Any(url => IsCompletionUrl(url, hasSeenSignInFlow));
                if (reachedCompletion && (DateTimeOffset.UtcNow - lastCookieCheck) >= TimeSpan.FromSeconds(2))
                {
                    lastCookieCheck = DateTimeOffset.UtcNow;
                    string? token = await ReadOAuthTokenOneShotViaCdpAsync(browserWsUri, closeBrowserOnSuccess: true, sessionCts.Token).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        return token;
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1), sessionCts.Token).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }

            return null;
        }
        finally
        {
            TerminateProcessGracefully(process);
        }
    }

    private static async Task<(int Port, Uri BrowserWsUri)> WaitForDevToolsEndpointAsync(
        Process process,
        string tempProfileDir,
        CancellationToken ct)
    {
        string portFile = Path.Combine(tempProfileDir, "DevToolsActivePort");
        var sw = Stopwatch.StartNew();

        while (sw.Elapsed < DevToolsPortTimeout)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                throw new InvalidOperationException("Browser closed before DevTools endpoint became ready.");
            }

            if (File.Exists(portFile))
            {
                try
                {
                    string[] lines = await File.ReadAllLinesAsync(portFile, ct).ConfigureAwait(false);
                    if (lines.Length >= 2
                        && int.TryParse(lines[0].Trim(), out int port)
                        && port is > 0 and <= 65535
                        && !string.IsNullOrWhiteSpace(lines[1]))
                    {
                        string wsPath = lines[1].Trim();
                        if (!wsPath.StartsWith('/'))
                        {
                            wsPath = "/" + wsPath;
                        }

                        return (port, new Uri($"ws://127.0.0.1:{port}{wsPath}"));
                    }
                }
                catch (IOException)
                {
                    // File still being flushed by Chromium.
                }
            }

            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        throw new TimeoutException("Timed out waiting for Chromium DevToolsActivePort.");
    }

    private static async Task<List<string>> FetchTargetUrlsAsync(
        HttpClient http,
        Uri listUri,
        CancellationToken ct)
    {
        var urls = new List<string>();
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(listUri, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return urls;
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return urls;
            }

            foreach (JsonElement target in doc.RootElement.EnumerateArray())
            {
                if (target.TryGetProperty("url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String)
                {
                    string? url = urlEl.GetString();
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        urls.Add(url);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Browser may be closing or transiently busy; next poll will observe process exit.
        }

        return urls;
    }

    internal static bool IsGoogleBlockedUrl(string url) =>
        url.Contains("deniedsigninrejected", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/signin/rejected", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSignInFlowUrl(string url) =>
        url.Contains("/v3/signin", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/signin/", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/ServiceLogin", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/InteractiveLogin", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/AccountChooser", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/challenge/", StringComparison.OrdinalIgnoreCase);

    internal static bool IsCompletionUrl(string url, bool hasSeenSignInFlow)
    {
        if (url.Contains("/o/oauth2/programmatic_auth", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/EmbeddedSetup#close", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!hasSeenSignInFlow)
        {
            return false;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed))
        {
            string host = parsed.Host;
            string path = parsed.AbsolutePath;

            if (host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
                && (path.Equals("/EmbeddedSetup", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/EmbeddedSetup/", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/CheckCookie", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (host.Equals("myaccount.google.com", StringComparison.OrdinalIgnoreCase)
                || host.Equals("photos.google.com", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<string?> ReadOAuthTokenOneShotViaCdpAsync(
        Uri browserWsUri,
        bool closeBrowserOnSuccess,
        CancellationToken ct)
    {
        using var ws = new ClientWebSocket();
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            await ws.ConnectAsync(browserWsUri, connectCts.Token).ConfigureAwait(false);

            string? token = await ReadOAuthTokenFromCookiesViaCdpAsync(ws, 1, connectCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(token) && closeBrowserOnSuccess)
            {
                await TryCloseBrowserViaCdpAsync(ws, 10).ConfigureAwait(false);
            }

            return token;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ws.State == WebSocketState.Open)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort close.
                }
            }
        }
    }

    private static async Task TryCloseBrowserOneShotAsync(Uri browserWsUri)
    {
        using var ws = new ClientWebSocket();
        try
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.ConnectAsync(browserWsUri, closeCts.Token).ConfigureAwait(false);
            await TryCloseBrowserViaCdpAsync(ws, 1).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort close.
        }
    }

    private static async Task<string?> ReadOAuthTokenFromCookiesViaCdpAsync(
        ClientWebSocket ws,
        int baseId,
        CancellationToken ct)
    {
        using (JsonDocument? doc = await SendCdpCommandAsync(ws, baseId, "Storage.getCookies", ct).ConfigureAwait(false))
        {
            string? token = ExtractOAuthTokenFromCookiesResponse(doc);
            if (!string.IsNullOrWhiteSpace(token))
            {
                return token;
            }
        }

        using (JsonDocument? doc = await SendCdpCommandAsync(ws, baseId + 1, "Network.getAllCookies", ct).ConfigureAwait(false))
        {
            string? token = ExtractOAuthTokenFromCookiesResponse(doc);
            if (!string.IsNullOrWhiteSpace(token))
            {
                return token;
            }
        }

        return null;
    }

    internal static string? ExtractOAuthTokenFromCookiesResponse(JsonDocument? doc)
    {
        if (doc is null)
        {
            return null;
        }

        if (!doc.RootElement.TryGetProperty("result", out JsonElement result)
            || !result.TryGetProperty("cookies", out JsonElement cookies)
            || cookies.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement cookie in cookies.EnumerateArray())
        {
            if (cookie.TryGetProperty("name", out JsonElement nameEl)
                && nameEl.ValueKind == JsonValueKind.String
                && string.Equals(nameEl.GetString(), "oauth_token", StringComparison.OrdinalIgnoreCase)
                && cookie.TryGetProperty("value", out JsonElement valEl)
                && valEl.ValueKind == JsonValueKind.String)
            {
                string? val = valEl.GetString()?.Trim();
                if (!string.IsNullOrEmpty(val))
                {
                    return val;
                }
            }
        }

        return null;
    }

    private static async Task TryCloseBrowserViaCdpAsync(ClientWebSocket ws, int id)
    {
        try
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            using JsonDocument? _ = await SendCdpCommandAsync(ws, id, "Browser.close", closeCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Browser may close socket immediately upon Browser.close.
        }
    }

    private static async Task<JsonDocument?> SendCdpCommandAsync(
        ClientWebSocket ws,
        int id,
        string method,
        CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open)
        {
            return null;
        }

        byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, method }));
        await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);

        byte[] buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (true)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            JsonDocument doc = JsonDocument.Parse(ms.ToArray());
            if (doc.RootElement.TryGetProperty("id", out JsonElement idEl)
                && idEl.ValueKind == JsonValueKind.Number
                && idEl.TryGetInt32(out int respId)
                && respId == id)
            {
                return doc;
            }

            doc.Dispose();
        }
    }

    private static void TerminateProcessGracefully(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            if (process.WaitForExit(2000))
            {
                return;
            }

            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
        catch
        {
            // Best-effort process cleanup.
        }
    }
}

/// <summary>
/// Coordinates host-side Google EmbeddedSetup browser login with strict local-loopback security boundaries
/// and guaranteed temporary profile cleanup.
/// </summary>
public sealed class GoogleBrowserLoginService : IDisposable
{
    private readonly ServerOptions options;
    private readonly ISetupOriginChecker originChecker;
    private readonly IGoogleBrowserEnvironment environment;
    private readonly IGoogleBrowserTokenCapturer tokenCapturer;
    private readonly IGooglePhotosEngine engine;
    private readonly GooglePhotosCredentialStore credentialStore;
    private readonly IWindowsWebView2TokenCapturer? webView2Capturer;
    private readonly ServerSettingsStore? settingsStore;
    private readonly TimeProvider timeProvider;

    private readonly object sync = new();
    private GoogleBrowserLoginStatus current = new("idle");
    private CancellationTokenSource? activeCts;

    public GoogleBrowserLoginService(
        ServerOptions options,
        ISetupOriginChecker originChecker,
        IGoogleBrowserEnvironment environment,
        IGoogleBrowserTokenCapturer tokenCapturer,
        IGooglePhotosEngine engine,
        GooglePhotosCredentialStore credentialStore,
        TimeProvider? timeProvider = null,
        IWindowsWebView2TokenCapturer? webView2Capturer = null,
        ServerSettingsStore? settingsStore = null)
    {
        this.options = options;
        this.originChecker = originChecker;
        this.environment = environment;
        this.tokenCapturer = tokenCapturer;
        this.engine = engine;
        this.credentialStore = credentialStore;
        this.webView2Capturer = webView2Capturer;
        this.settingsStore = settingsStore;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    private bool HasDesktopLoopbackContext(HttpContext context) =>
        !options.IsWideBind
        && originChecker.IsLoopback(context)
        && !environment.IsNoBrowserEnvSet()
        && environment.HasDesktopDisplay();

    public IReadOnlyList<string> GetAvailableMethods(HttpContext context)
    {
        if (!HasDesktopLoopbackContext(context))
        {
            return [];
        }

        var methods = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(environment.FindChromiumExecutable()))
        {
            methods.Add(GoogleLoginMethods.Browser);
        }

        if (OperatingSystem.IsWindows() && webView2Capturer is { IsAvailable: true })
        {
            methods.Add(GoogleLoginMethods.WebView2);
        }

        return methods;
    }

    public string GetPreferredMethod(HttpContext context)
    {
        IReadOnlyList<string> available = GetAvailableMethods(context);
        string persisted = GoogleLoginMethods.Normalize(settingsStore?.Snapshot().Preferences?.GooglePhotosLoginMethod);
        if (available.Contains(persisted, StringComparer.OrdinalIgnoreCase))
        {
            return persisted;
        }

        return available.Count > 0 ? available[0] : GoogleLoginMethods.Browser;
    }

    public bool IsAvailable(HttpContext context) =>
        GetAvailableMethods(context).Count > 0;

    public GoogleBrowserLoginStatus GetStatus()
    {
        lock (sync)
        {
            return current;
        }
    }

    public (bool Started, int StatusCode, string? ErrorCode, string? ErrorMessage, GoogleBrowserLoginStatus Status) TryStart(
        HttpContext context,
        string? proxyOverride = null,
        string? methodOverride = null)
    {
        IReadOnlyList<string> available = GetAvailableMethods(context);
        if (available.Count == 0)
        {
            return (
                false,
                StatusCodes.Status403Forbidden,
                "BROWSER_LOGIN_DISABLED",
                "Host browser login is only available in local desktop mode from localhost.",
                GetStatus());
        }

        string method = !string.IsNullOrWhiteSpace(methodOverride)
            ? GoogleLoginMethods.Normalize(methodOverride)
            : GetPreferredMethod(context);

        if (!available.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            string code = method == GoogleLoginMethods.WebView2 ? "WEBVIEW2_UNAVAILABLE" : "BROWSER_LOGIN_DISABLED";
            return (
                false,
                StatusCodes.Status403Forbidden,
                code,
                $"Requested login method '{method}' is not available on this host.",
                GetStatus());
        }

        if (!string.IsNullOrWhiteSpace(methodOverride) && settingsStore is not null)
        {
            settingsStore.Update(s =>
            {
                ServerPreferences prev = s.Preferences ?? new ServerPreferences();
                return s with { Preferences = prev with { GooglePhotosLoginMethod = method } };
            });
        }

        string? browserPath = method == GoogleLoginMethods.Browser ? environment.FindChromiumExecutable() : null;
        CancellationTokenSource cts;
        GoogleBrowserLoginStatus snapshot;

        lock (sync)
        {
            if (activeCts is not null && current.State is "launching" or "waiting" or "exchanging")
            {
                return (
                    false,
                    StatusCodes.Status409Conflict,
                    "BROWSER_LOGIN_IN_PROGRESS",
                    "A Google browser login session is already in progress.",
                    current);
            }

            activeCts?.Dispose();
            cts = new CancellationTokenSource();
            activeCts = cts;
            current = new GoogleBrowserLoginStatus(
                State: "launching",
                StartedAt: timeProvider.GetUtcNow(),
                Method: method);
            snapshot = current;
        }

        string effectiveProxy = proxyOverride is not null
            ? proxyOverride.Trim()
            : credentialStore.GetSnapshot().Proxy;
        string tempProfileDir = Path.Combine(
            environment.ResolveTempProfileParentDir(),
            "google-login-" + Guid.NewGuid().ToString("N"));

        _ = Task.Run(() => RunLoginAsync(method, browserPath, effectiveProxy, tempProfileDir, cts));
        return (true, StatusCodes.Status202Accepted, null, null, snapshot);
    }

    public GoogleBrowserLoginStatus Cancel()
    {
        lock (sync)
        {
            if (activeCts is not null && current.State is "launching" or "waiting" or "exchanging")
            {
                activeCts.Cancel();
                current = current with
                {
                    State = "cancelled",
                    FinishedAt = timeProvider.GetUtcNow()
                };
            }

            return current;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = null;
        }
    }

    private async Task RunLoginAsync(
        string method,
        string? browserPath,
        string effectiveProxy,
        string tempProfileDir,
        CancellationTokenSource cts)
    {
        try
        {
            string? oauthToken = method == GoogleLoginMethods.WebView2
                ? await webView2Capturer!.CaptureOAuthTokenAsync(
                    effectiveProxy,
                    tempProfileDir,
                    onWindowReady: () => UpdateState(cts, s => s with { State = "waiting" }),
                    cts.Token).ConfigureAwait(false)
                : await tokenCapturer.CaptureOAuthTokenAsync(
                    browserPath!,
                    effectiveProxy,
                    tempProfileDir,
                    onWindowReady: () => UpdateState(cts, s => s with { State = "waiting" }),
                    cts.Token).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(oauthToken))
            {
                UpdateState(cts, s => s with
                {
                    State = "cancelled",
                    ErrorCode = "BROWSER_LOGIN_CANCELLED",
                    ErrorMessage = "Browser window closed before Google sign-in completed.",
                    FinishedAt = timeProvider.GetUtcNow()
                });
                return;
            }

            UpdateState(cts, s => s with { State = "exchanging" });

            var config = new GooglePhotosSyncConfig
            {
                AuthMethod = GooglePhotosAuthMethod.OAuthCookie,
                OAuthTokenCookie = oauthToken.Trim(),
                Proxy = effectiveProxy
            };

            GooglePhotosAuthTestResult authResult = await engine.TestAuthAsync(config, cts.Token).ConfigureAwait(false);
            if (!authResult.Success)
            {
                UpdateState(cts, s => s with
                {
                    State = "failed",
                    ErrorCode = "GOOGLE_AUTH_FAILED",
                    ErrorMessage = authResult.ErrorMessage ?? "Google Photos authentication failed.",
                    FinishedAt = timeProvider.GetUtcNow()
                });
                return;
            }

            string persistedCredential = !string.IsNullOrWhiteSpace(authResult.ExchangedAuthData)
                ? authResult.ExchangedAuthData!
                : config.EffectiveAuthCredential;

            GooglePhotosCredentialSnapshot saved = credentialStore.SaveAuthorized(persistedCredential, authResult.Email);
            UpdateState(cts, s => s with
            {
                State = "succeeded",
                Email = saved.Email,
                FinishedAt = timeProvider.GetUtcNow()
            });
        }
        catch (OperationCanceledException)
        {
            UpdateState(cts, s => s with
            {
                State = "cancelled",
                FinishedAt = timeProvider.GetUtcNow()
            });
        }
        catch (GoogleBrowserLoginException ex)
        {
            UpdateState(cts, s => s with
            {
                State = "failed",
                ErrorCode = ex.ErrorCode,
                ErrorMessage = ex.Message,
                FinishedAt = timeProvider.GetUtcNow()
            });
        }
        catch (Exception ex)
        {
            UpdateState(cts, s => s with
            {
                State = "failed",
                ErrorCode = "BROWSER_LOGIN_FAILED",
                ErrorMessage = ex.Message,
                FinishedAt = timeProvider.GetUtcNow()
            });
        }
        finally
        {
            CleanupTempProfileDir(tempProfileDir);
            lock (sync)
            {
                if (ReferenceEquals(activeCts, cts))
                {
                    activeCts = null;
                }
            }

            cts.Dispose();
        }
    }

    private void UpdateState(CancellationTokenSource cts, Func<GoogleBrowserLoginStatus, GoogleBrowserLoginStatus> transform)
    {
        lock (sync)
        {
            if (ReferenceEquals(activeCts, cts))
            {
                current = transform(current);
            }
        }
    }

    private static void CleanupTempProfileDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 2)
                {
                    Thread.Sleep(250);
                }
            }
        }
    }
}
