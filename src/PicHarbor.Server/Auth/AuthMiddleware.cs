using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Auth;

/// <summary>
/// Enforces HttpOnly session-cookie authentication on all API endpoints (except <c>/api/health</c>
/// and <c>/api/auth/login</c>) and <c>/gallery-assets/*</c>, while allowing the static web UI shell
/// and locale files so unauthenticated users can reach the login screen.
/// When the server has not completed first-run initialization, non-wizard API endpoints return 503
/// <c>SERVER_NOT_INITIALIZED</c> instead of exposing uninitialized data.
/// </summary>
public sealed class AuthMiddleware(
    RequestDelegate next,
    SessionStore sessions,
    ApiTokenService apiTokens,
    ServerOptions options,
    ServerSettingsStore settingsStore)
{
    public async Task InvokeAsync(HttpContext context)
    {
        PathString path = context.Request.Path;
        bool initialized = ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot());

        if (!initialized)
        {
            if (IsPublicPath(path) || IsFirstRunWizardApiPath(path))
            {
                await next(context);
                return;
            }

            if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                || path.StartsWithSegments("/gallery-assets", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(ApiError.Payload(
                    "SERVER_NOT_INITIALIZED",
                    "PicHarbor Server has not completed initial setup."));
                return;
            }
        }

        if (IsPublicPath(path))
        {
            await next(context);
            return;
        }

        string? token = context.Request.Cookies[SessionStore.CookieName];
        if (sessions.TryValidate(token, out SessionInfo? session))
        {
            context.Items[typeof(SessionInfo)] = session!;
            await next(context);
            return;
        }

        string? bearer = ExtractApiToken(context.Request);
        if (apiTokens.TryValidate(bearer, out PersistedApiToken? apiTok))
        {
            context.Items[typeof(PersistedApiToken)] = apiTok!;
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(ApiError.Payload("AUTH_REQUIRED", "Authentication required."));
    }

    private static bool IsFirstRunWizardApiPath(PathString path) =>
        path.StartsWithSegments("/api/wizard", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/fs/browse", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractApiToken(HttpRequest req)
    {
        if (req.Headers.TryGetValue("Authorization", out var authValues))
        {
            string? auth = authValues.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return auth[7..].Trim();
            }
        }

        if (req.Headers.TryGetValue(ApiTokenService.HeaderName, out var hdrValues))
        {
            return hdrValues.FirstOrDefault()?.Trim();
        }

        return null;
    }

    private static bool IsPublicPath(PathString path) =>
        path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/status", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/setup", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/app.css", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/mobile.css", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/sw.js", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/icons", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/locales", StringComparison.OrdinalIgnoreCase)
        || (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWithSegments("/gallery-assets", StringComparison.OrdinalIgnoreCase)
            && !Path.HasExtension(path.Value));
}
