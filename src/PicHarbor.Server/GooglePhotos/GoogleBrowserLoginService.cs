using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.GooglePhotos;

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
    DateTimeOffset? FinishedAt = null);

public interface IGoogleBrowserEnvironment
{
    bool IsNoBrowserEnvSet();
    bool HasDesktopDisplay();
    string ResolveTempProfileParentDir();
}

public interface IGoogleBrowserTokenCapturer
{
    bool IsAvailable { get; }

    Task<string?> CaptureOAuthTokenAsync(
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
}

/// <summary>
/// Coordinates local desktop Google EmbeddedSetup sign-in via the embedded WebView2 window
/// on Windows, enforcing loopback security boundaries and temporary profile cleanup.
/// Non-Windows hosts fall back to manual <c>oauth_token</c> entry.
/// </summary>
public sealed class GoogleBrowserLoginService : IDisposable
{
    private readonly ServerOptions options;
    private readonly ISetupOriginChecker originChecker;
    private readonly IGoogleBrowserEnvironment environment;
    private readonly IGoogleBrowserTokenCapturer tokenCapturer;
    private readonly IGooglePhotosEngine engine;
    private readonly GooglePhotosCredentialStore credentialStore;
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
        TimeProvider? timeProvider = null)
    {
        this.options = options;
        this.originChecker = originChecker;
        this.environment = environment;
        this.tokenCapturer = tokenCapturer;
        this.engine = engine;
        this.credentialStore = credentialStore;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsAvailable(HttpContext context) =>
        !options.IsWideBind
        && originChecker.IsLoopback(context)
        && !environment.IsNoBrowserEnvSet()
        && environment.HasDesktopDisplay()
        && tokenCapturer.IsAvailable;

    public GoogleBrowserLoginStatus GetStatus()
    {
        lock (sync)
        {
            return current;
        }
    }

    public (bool Started, int StatusCode, string? ErrorCode, string? ErrorMessage, GoogleBrowserLoginStatus Status) TryStart(
        HttpContext context,
        string? proxyOverride = null)
    {
        if (!IsAvailable(context))
        {
            return (
                false,
                StatusCodes.Status403Forbidden,
                "BROWSER_LOGIN_DISABLED",
                "Embedded Google sign-in window is only available in local Windows desktop mode from localhost.",
                GetStatus());
        }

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
                    "A Google sign-in session is already in progress.",
                    current);
            }

            activeCts?.Dispose();
            cts = new CancellationTokenSource();
            activeCts = cts;
            current = new GoogleBrowserLoginStatus(
                State: "launching",
                StartedAt: timeProvider.GetUtcNow());
            snapshot = current;
        }

        string effectiveProxy = proxyOverride is not null
            ? proxyOverride.Trim()
            : credentialStore.GetSnapshot().Proxy;
        string tempProfileDir = Path.Combine(
            environment.ResolveTempProfileParentDir(),
            "google-login-" + Guid.NewGuid().ToString("N"));

        _ = Task.Run(() => RunLoginAsync(effectiveProxy, tempProfileDir, cts));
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
        string effectiveProxy,
        string tempProfileDir,
        CancellationTokenSource cts)
    {
        try
        {
            string? oauthToken = await tokenCapturer.CaptureOAuthTokenAsync(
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
                    ErrorMessage = "Login window closed before Google sign-in completed.",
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
