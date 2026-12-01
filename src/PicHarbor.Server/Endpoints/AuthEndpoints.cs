using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record LoginRequest(string? Password);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/health", (ServerOptions options, LibraryRootRegistry libraries) =>
            Results.Ok(new
            {
                status = "ok",
                mode = options.BindMode,
                libraryCount = libraries.All.Count
            }));

        endpoints.MapPost("/api/auth/login", (
            LoginRequest? body,
            ServerOptions options,
            SessionStore sessions,
            HttpContext context) =>
        {
            if (!PasswordHasher.IsValidFormat(options.PasswordHash))
            {
                return ApiError.Result(
                    StatusCodes.Status503ServiceUnavailable,
                    "AUTH_NOT_CONFIGURED",
                    "Server password hash is not configured.");
            }

            if (body is null || string.IsNullOrEmpty(body.Password) || !PasswordHasher.Verify(body.Password, options.PasswordHash))
            {
                return ApiError.Result(
                    StatusCodes.Status401Unauthorized,
                    "AUTH_INVALID_CREDENTIALS",
                    "Invalid password.");
            }

            SessionInfo session = sessions.Create();
            context.Response.Cookies.Append(SessionStore.CookieName, session.Token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = false, // Plain HTTP must remain supported on LAN/localhost.
                Path = "/",
                Expires = session.ExpiresAt
            });

            return Results.Ok(new
            {
                authenticated = true,
                expiresAt = session.ExpiresAt
            });
        });

        endpoints.MapPost("/api/auth/logout", (SessionStore sessions, HttpContext context) =>
        {
            string? token = context.Request.Cookies[SessionStore.CookieName];
            sessions.Revoke(token);
            context.Response.Cookies.Delete(SessionStore.CookieName, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Path = "/"
            });
            return Results.Ok(new { authenticated = false });
        });

        endpoints.MapGet("/api/auth/session", (HttpContext context) =>
        {
            var session = (SessionInfo)context.Items[typeof(SessionInfo)]!;
            return Results.Ok(new
            {
                authenticated = true,
                expiresAt = session.ExpiresAt
            });
        });

        return endpoints;
    }
}
