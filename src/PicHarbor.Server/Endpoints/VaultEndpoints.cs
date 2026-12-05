using PicHarbor.Server.Auth;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using PicHarbor.Server.Vault;

namespace PicHarbor.Server.Endpoints;

public static class VaultEndpoints
{
    public static void MapVaultEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/vault/status", async (
            HttpContext http,
            IVaultBridge vault,
            UnlockSessionLeaseStore leaseStore,
            ServerSettingsStore settingsStore,
            CancellationToken ct) =>
        {
            VaultBridgeStatus status = await vault.QueryStatusAsync(ct);
            int defaultDuration = settingsStore.Snapshot().ServerOnly?.DefaultUnlockDurationMinutes ?? 30;
            string sessionKey = ResolveSessionKey(http);
            (bool sessionUnlocked, int? remainingSeconds, DateTimeOffset? expiresAtUtc) = leaseStore.GetSessionState(sessionKey);

            // When vault is enabled (HasPassword), each browser session has its own independent unlock lease.
            // A second machine's new session starts locked even if another session unlocked the archive.
            bool effectiveUnlocked = !status.HasPassword || (status.IsUnlocked && sessionUnlocked);
            return Results.Ok(new
            {
                status.Supported,
                status.ServiceAvailable,
                status.HasPassword,
                isUnlocked = effectiveUnlocked,
                physicalUnlocked = status.IsUnlocked,
                sessionUnlocked,
                remainingSeconds,
                expiresAtUtc,
                defaultUnlockDurationMinutes = defaultDuration,
                status.TotpBound,
                status.LockoutRemainingSeconds,
                status.IdleTimeoutMinutes,
                status.ProtectedRoots,
                status.OperationInProgress
            });
        });

        app.MapPost("/api/vault/unlock", async (
            HttpContext http,
            VaultUnlockRequest? body,
            IVaultBridge vault,
            UnlockSessionLeaseStore leaseStore,
            ServerSettingsStore settingsStore,
            LibraryRootRegistry registry,
            TaskProgressHub hub,
            CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Password))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Password is required.");
            }

            VaultCommandResult result = await vault.UnlockAsync(body.Password, ct);
            if (!result.Ok)
            {
                return ToErrorResult(result);
            }

            int durationMinutes = body.DurationMinutes
                ?? settingsStore.Snapshot().ServerOnly?.DefaultUnlockDurationMinutes
                ?? 30;
            string sessionKey = ResolveSessionKey(http);
            UnlockLeaseInfo lease = leaseStore.Grant(sessionKey, durationMinutes);

            registry.Refresh();
            BroadcastVaultEvent(hub, "vault.unlocked");
            VaultBridgeStatus unlockedStatus = result.Status ?? await vault.QueryStatusAsync(ct);
            return Results.Ok(new
            {
                unlockedStatus.Supported,
                unlockedStatus.ServiceAvailable,
                unlockedStatus.HasPassword,
                isUnlocked = true,
                physicalUnlocked = unlockedStatus.IsUnlocked,
                sessionUnlocked = true,
                expiresAtUtc = lease.ExpiresAtUtc,
                durationMinutes,
                unlockedStatus.TotpBound,
                unlockedStatus.LockoutRemainingSeconds,
                unlockedStatus.IdleTimeoutMinutes,
                unlockedStatus.ProtectedRoots,
                unlockedStatus.OperationInProgress
            });
        });

        app.MapPost("/api/vault/lock", async (
            HttpContext http,
            IVaultBridge vault,
            UnlockSessionLeaseStore leaseStore,
            LibraryRootRegistry registry,
            TaskProgressHub hub,
            CancellationToken ct) =>
        {
            string sessionKey = ResolveSessionKey(http);
            bool noRemainingSessions = leaseStore.RevokeSession(sessionKey);
            if (!noRemainingSessions)
            {
                VaultBridgeStatus current = await vault.QueryStatusAsync(ct);
                return Results.Ok(new
                {
                    current.Supported,
                    current.ServiceAvailable,
                    current.HasPassword,
                    isUnlocked = false,
                    physicalUnlocked = current.IsUnlocked,
                    sessionUnlocked = false,
                    current.TotpBound,
                    current.LockoutRemainingSeconds,
                    current.IdleTimeoutMinutes,
                    current.ProtectedRoots,
                    current.OperationInProgress
                });
            }

            VaultCommandResult result = await vault.LockAsync(ct);
            if (!result.Ok)
            {
                return ToErrorResult(result);
            }

            registry.Refresh();
            BroadcastVaultEvent(hub, "vault.locked");
            return Results.Ok(result.Status);
        });

        app.MapPost("/api/vault/reset-password-totp", async (
            VaultResetTotpRequest? body,
            IVaultBridge vault,
            CancellationToken ct) =>
        {
            if (body is null
                || string.IsNullOrWhiteSpace(body.TotpCode)
                || string.IsNullOrWhiteSpace(body.NewPassword))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "TOTP code and new password are required.");
            }

            VaultCommandResult result = await vault.ResetPasswordWithTotpAsync(body.TotpCode.Trim(), body.NewPassword, ct);
            if (!result.Ok)
            {
                return ToErrorResult(result);
            }

            return Results.Ok(new { reset = true, status = result.Status });
        });

        app.MapPut("/api/vault/idle-timeout", (VaultIdleTimeoutRequest? body, IVaultBridge vault) =>
        {
            if (body is null || body.Minutes < 0 || body.Minutes > 1440)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Minutes must be between 0 and 1440.");
            }

            vault.SetIdleTimeoutMinutes(body.Minutes);
            return Results.Ok(new { idleTimeoutMinutes = vault.GetIdleTimeoutMinutes() });
        });
    }

    private static IResult ToErrorResult(VaultCommandResult result)
    {
        int statusCode = result.ErrorCode switch
        {
            "VAULT_UNSUPPORTED_PLATFORM" => StatusCodes.Status403Forbidden,
            "VAULT_SERVICE_UNAVAILABLE" => StatusCodes.Status503ServiceUnavailable,
            "VAULT_LOCKED_OUT" => StatusCodes.Status429TooManyRequests,
            "VAULT_INVALID_PASSWORD" or "VAULT_INVALID_TOTP" => StatusCodes.Status401Unauthorized,
            _ => StatusCodes.Status400BadRequest
        };

        return Results.Json(
            new
            {
                error = new
                {
                    code = result.ErrorCode ?? "UNKNOWN",
                    message = result.ErrorMessage ?? "Vault operation failed.",
                    lockoutSeconds = result.LockoutSeconds
                }
            },
            statusCode: statusCode);
    }

    private static void BroadcastVaultEvent(TaskProgressHub hub, string type)
    {
        hub.Publish(new TaskProgressEvent(
            Type: type,
            Timestamp: DateTimeOffset.UtcNow,
            TaskId: "vault",
            Kind: default,
            State: ServerTaskState.Completed,
            PlannedCount: 0,
            CompletedCount: 0,
            CopiedCount: 0,
            SkippedCount: 0,
            FailedCount: 0,
            TotalBytes: 0,
            BytesTransferred: 0,
            CurrentItem: null,
            ErrorCode: null,
            ErrorMessage: null,
            SpeedBytesPerSecond: 0,
            SupportsPause: false));
    }

    private static string ResolveSessionKey(HttpContext http)
    {
        if (http.Items.TryGetValue(typeof(SessionInfo), out object? obj) && obj is SessionInfo s)
        {
            return s.Token;
        }

        if (http.Request.Cookies.TryGetValue(SessionStore.CookieName, out string? cookie) && !string.IsNullOrWhiteSpace(cookie))
        {
            return cookie;
        }

        return "default-session";
    }

    public sealed record VaultUnlockRequest(string? Password, int? DurationMinutes = null);
    public sealed record VaultResetTotpRequest(string? TotpCode, string? NewPassword);
    public sealed record VaultIdleTimeoutRequest(int Minutes);
}
