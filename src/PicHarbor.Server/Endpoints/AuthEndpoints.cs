using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record LoginRequest(string? Password);

public sealed record SetupPasswordRequest(string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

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

        endpoints.MapGet("/api/auth/status", (
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            SessionStore sessions,
            HttpContext context) =>
        {
            string? token = context.Request.Cookies[SessionStore.CookieName];
            bool authenticated = sessions.TryValidate(token, out _);
            bool initialized = ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot());
            return Results.Ok(new
            {
                initialized,
                setupRequired = passwordStore.IsSetupRequired,
                authenticated
            });
        });

        endpoints.MapPost("/api/auth/setup", (
            SetupPasswordRequest? body,
            ServerOptions options,
            ServerSettingsStore settingsStore,
            ServerPasswordStore passwordStore,
            ISetupOriginChecker originChecker,
            SessionStore sessions,
            HttpContext context) =>
        {
            bool isUninitialized = !ServerLaunchManager.IsInitialized(options, settingsStore.Snapshot());
            if ((options.IsWideBind && !isUninitialized) || !originChecker.IsLoopback(context))
            {
                return ApiError.Result(
                    StatusCodes.Status403Forbidden,
                    "AUTH_SETUP_FORBIDDEN",
                    "First-run password setup is only allowed from localhost in local mode.");
            }

            if (!passwordStore.IsSetupRequired)
            {
                return ApiError.Result(
                    StatusCodes.Status409Conflict,
                    "AUTH_ALREADY_CONFIGURED",
                    "Server password is already configured.");
            }

            if (body is null || string.IsNullOrEmpty(body.Password) || body.Password.Length < ServerPasswordStore.MinimumPasswordLength)
            {
                return ApiError.Result(
                    StatusCodes.Status400BadRequest,
                    "PASSWORD_TOO_SHORT",
                    $"Password must be at least {ServerPasswordStore.MinimumPasswordLength} characters.");
            }

            if (!passwordStore.TryCompleteSetup(body.Password, out string? errorCode))
            {
                int status = errorCode == "AUTH_ALREADY_CONFIGURED"
                    ? StatusCodes.Status409Conflict
                    : StatusCodes.Status400BadRequest;
                return ApiError.Result(status, errorCode ?? "INVALID_REQUEST", "Could not complete password setup.");
            }

            SessionInfo session = IssueSessionCookie(sessions, context);
            return Results.Ok(new
            {
                setupRequired = false,
                authenticated = true,
                expiresAt = session.ExpiresAt
            });
        });

        endpoints.MapPost("/api/auth/login", (
            LoginRequest? body,
            ServerPasswordStore passwordStore,
            SessionStore sessions,
            HttpContext context) =>
        {
            string activeHash = passwordStore.CurrentHash;
            if (!PasswordHasher.IsValidFormat(activeHash))
            {
                return ApiError.Result(
                    StatusCodes.Status503ServiceUnavailable,
                    "AUTH_NOT_CONFIGURED",
                    "Server password hash is not configured.");
            }

            if (body is null || string.IsNullOrEmpty(body.Password) || !PasswordHasher.Verify(body.Password, activeHash))
            {
                return ApiError.Result(
                    StatusCodes.Status401Unauthorized,
                    "AUTH_INVALID_CREDENTIALS",
                    "Invalid password.");
            }

            SessionInfo session = IssueSessionCookie(sessions, context);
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

        endpoints.MapPost("/api/auth/change-password", (
            ChangePasswordRequest? body,
            ServerPasswordStore passwordStore,
            SessionStore sessions,
            HttpContext context) =>
        {
            if (body is null || string.IsNullOrEmpty(body.CurrentPassword) || string.IsNullOrEmpty(body.NewPassword))
            {
                return ApiError.Result(
                    StatusCodes.Status400BadRequest,
                    "INVALID_REQUEST",
                    "Both currentPassword and newPassword are required.");
            }

            if (!passwordStore.TryChangePassword(body.CurrentPassword, body.NewPassword, out string? errorCode))
            {
                int status = errorCode == "AUTH_INVALID_CREDENTIALS"
                    ? StatusCodes.Status401Unauthorized
                    : StatusCodes.Status400BadRequest;
                return ApiError.Result(status, errorCode ?? "INVALID_REQUEST", "Could not change password.");
            }

            // Q1: Revoke all existing sessions and immediately re-issue a fresh cookie for this browser.
            sessions.RevokeAll();
            SessionInfo renewed = IssueSessionCookie(sessions, context);
            return Results.Ok(new { changed = true, expiresAt = renewed.ExpiresAt });
        });

        return endpoints;
    }

    internal static SessionInfo IssueSessionCookie(SessionStore sessions, HttpContext context)
    {
        SessionInfo session = sessions.Create();
        context.Response.Cookies.Append(SessionStore.CookieName, session.Token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = false, // Plain HTTP must remain supported on LAN/localhost.
            Path = "/",
            Expires = session.ExpiresAt
        });
        return session;
    }
}
