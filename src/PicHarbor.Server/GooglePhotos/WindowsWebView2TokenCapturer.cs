using System.Diagnostics;
using System.Text.Json;
using PicHarbor.Core.GooglePhotos;

namespace PicHarbor.Server.GooglePhotos;

public interface IWindowsWebView2TokenCapturer
{
    bool IsAvailable { get; }

    Task<string?> CaptureOAuthTokenAsync(
        string? proxy,
        string tempProfileDir,
        Action onWindowReady,
        CancellationToken ct);
}

/// <summary>
/// Route B (Windows only): launches the standalone <c>PicHarbor.WebView2LoginHost.exe</c>
/// window which embeds WebView2 with the cleaned User-Agent and captures <c>oauth_token</c>
/// via CookieManager / navigation events (matching WPF <c>GoogleLoginWindow</c>).
/// </summary>
public sealed class WindowsWebView2TokenCapturer : IWindowsWebView2TokenCapturer
{
    private const string HostExecutableName = "PicHarbor.WebView2LoginHost.exe";
    private static readonly TimeSpan LoginSessionTimeout = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public bool IsAvailable =>
        OperatingSystem.IsWindows() && FindHostExecutable() is not null;

    public async Task<string?> CaptureOAuthTokenAsync(
        string? proxy,
        string tempProfileDir,
        Action onWindowReady,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new GoogleBrowserLoginException(
                "WEBVIEW2_UNAVAILABLE",
                "Embedded WebView2 login is only supported on Windows.");
        }

        string? hostExe = FindHostExecutable();
        if (string.IsNullOrWhiteSpace(hostExe))
        {
            throw new GoogleBrowserLoginException(
                "WEBVIEW2_UNAVAILABLE",
                "PicHarbor.WebView2LoginHost.exe was not found next to PicHarbor.Server.");
        }

        Directory.CreateDirectory(tempProfileDir);
        string outputFile = Path.Combine(tempProfileDir, "login-result.json");
        string readyFile = Path.Combine(tempProfileDir, "login-ready.flag");
        string webViewDataDir = Path.Combine(tempProfileDir, "wv2");

        var psi = new ProcessStartInfo
        {
            FileName = hostExe,
            UseShellExecute = false,
            CreateNoWindow = false
        };
        psi.ArgumentList.Add("--user-data-dir");
        psi.ArgumentList.Add(webViewDataDir);
        psi.ArgumentList.Add("--output-file");
        psi.ArgumentList.Add(outputFile);
        psi.ArgumentList.Add("--ready-file");
        psi.ArgumentList.Add(readyFile);

        string proxyArg = GooglePhotosSyncEngine.BuildWebView2ProxyArguments(proxy);
        if (!string.IsNullOrWhiteSpace(proxyArg))
        {
            psi.ArgumentList.Add("--proxy-arg");
            psi.ArgumentList.Add(proxyArg);
        }

        using Process? process = Process.Start(psi);
        if (process is null)
        {
            throw new GoogleBrowserLoginException(
                "WEBVIEW2_INIT_FAILED",
                "Failed to launch PicHarbor.WebView2LoginHost.exe.");
        }

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sessionCts.CancelAfter(LoginSessionTimeout);

        bool readySignaled = false;
        try
        {
            Task exitTask = process.WaitForExitAsync(sessionCts.Token);
            while (!exitTask.IsCompleted)
            {
                if (!readySignaled && File.Exists(readyFile))
                {
                    readySignaled = true;
                    onWindowReady();
                }

                await Task.WhenAny(exitTask, Task.Delay(200, sessionCts.Token)).ConfigureAwait(false);
            }

            await exitTask.ConfigureAwait(false);

            if (File.Exists(outputFile))
            {
                string json = await File.ReadAllTextAsync(outputFile, ct).ConfigureAwait(false);
                HostResult? result = JsonSerializer.Deserialize<HostResult>(json, JsonOptions);
                if (result is not null)
                {
                    if (result.Ok && !string.IsNullOrWhiteSpace(result.OAuthToken))
                    {
                        return result.OAuthToken.Trim();
                    }

                    if (string.Equals(result.ErrorCode, "BROWSER_LOGIN_CANCELLED", StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    if (!string.IsNullOrWhiteSpace(result.ErrorCode))
                    {
                        throw new GoogleBrowserLoginException(
                            result.ErrorCode,
                            result.ErrorMessage ?? "Embedded WebView2 login failed.");
                    }
                }
            }

            if (process.ExitCode == 2)
            {
                return null;
            }

            throw new GoogleBrowserLoginException(
                "WEBVIEW2_INIT_FAILED",
                $"Embedded WebView2 login host exited with code {process.ExitCode}.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new GoogleBrowserLoginException(
                "BROWSER_LOGIN_TIMEOUT",
                "Google sign-in timed out.");
        }
        finally
        {
            TerminateProcess(process);
        }
    }

    private static string? FindHostExecutable()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, HostExecutableName),
            Path.Combine(baseDir, "webview2-host", HostExecutableName)
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static void TerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed record HostResult(
        bool Ok,
        string? OAuthToken,
        string? ErrorCode,
        string? ErrorMessage);
}
