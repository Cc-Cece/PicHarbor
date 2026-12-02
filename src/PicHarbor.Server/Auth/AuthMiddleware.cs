using PicHarbor.Server.Endpoints;

namespace PicHarbor.Server.Auth;

/// <summary>
/// Enforces HttpOnly session-cookie authentication on all API endpoints (except <c>/api/health</c>
/// and <c>/api/auth/login</c>) and <c>/gallery-assets/*</c>, while allowing the static web UI shell
/// and locale files so unauthenticated users can reach the login screen.
/// </summary>
public sealed class AuthMiddleware(RequestDelegate next, SessionStore sessions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        PathString path = context.Request.Path;
        if (IsPublicPath(path))
        {
            await next(context);
            return;
        }

        string? token = context.Request.Cookies[SessionStore.CookieName];
        if (!sessions.TryValidate(token, out SessionInfo? session))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(ApiError.Payload("AUTH_REQUIRED", "Authentication required."));
            return;
        }

        context.Items[typeof(SessionInfo)] = session!;
        await next(context);
    }

    private static bool IsPublicPath(PathString path) =>
        path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/status", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/setup", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/app.css", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/icons", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/locales", StringComparison.OrdinalIgnoreCase);
}
