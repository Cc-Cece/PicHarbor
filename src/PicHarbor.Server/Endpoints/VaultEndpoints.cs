using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using PicHarbor.Server.Vault;

namespace PicHarbor.Server.Endpoints;

public static class VaultEndpoints
{
    public static void MapVaultEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/vault/status", async (IVaultBridge vault, CancellationToken ct) =>
        {
            VaultBridgeStatus status = await vault.QueryStatusAsync(ct);
            return Results.Ok(status);
        });

        app.MapPost("/api/vault/unlock", async (
            VaultUnlockRequest? body,
            IVaultBridge vault,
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

            registry.Refresh();
            BroadcastVaultEvent(hub, "vault.unlocked", "unlocked");
            return Results.Ok(result.Status);
        });

        app.MapPost("/api/vault/lock", async (
            IVaultBridge vault,
            LibraryRootRegistry registry,
            TaskProgressHub hub,
            CancellationToken ct) =>
        {
            VaultCommandResult result = await vault.LockAsync(ct);
            if (!result.Ok)
            {
                return ToErrorResult(result);
            }

            registry.Refresh();
            BroadcastVaultEvent(hub, "vault.locked", "locked");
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

    private static void BroadcastVaultEvent(TaskProgressHub hub, string type, string state)
    {
        hub.Publish(new TaskProgressEvent(
            Type: type,
            Timestamp: DateTimeOffset.UtcNow,
            TaskId: "vault",
            Kind: "Vault",
            State: state,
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

    public sealed record VaultUnlockRequest(string? Password);
    public sealed record VaultResetTotpRequest(string? TotpCode, string? NewPassword);
    public sealed record VaultIdleTimeoutRequest(int Minutes);
}
