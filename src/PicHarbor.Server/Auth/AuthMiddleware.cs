using PicHarbor.Server.Endpoints;

namespace PicHarbor.Server.Auth;

/// <summary>
/// Enforces HttpOnly session-cookie authentication on all endpoints except <c>/api/health</c>
/// and <c>/api/auth/login</c>.
/// </summary>
public sealed class AuthMiddleware(RequestDelegate next, SessionStore sessions)
{
    public async Task InvokeAsync(HttpContext context)
    {
        PathString path = context.Request.Path;
        if (IsPublicEndpoint(path))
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

    private static bool IsPublicEndpoint(PathString path) =>
        path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase);
}
