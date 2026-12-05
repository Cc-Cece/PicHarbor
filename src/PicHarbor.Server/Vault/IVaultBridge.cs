namespace PicHarbor.Server.Vault;

public sealed record VaultBridgeStatus(
    bool Supported,
    bool ServiceAvailable,
    bool HasPassword,
    bool IsUnlocked,
    bool TotpBound,
    IReadOnlyList<string> ProtectedRoots,
    int LockoutRemainingSeconds,
    int IdleTimeoutMinutes,
    bool OperationInProgress);

public sealed record VaultCommandResult(
    bool Ok,
    string? ErrorCode,
    string? ErrorMessage,
    int LockoutSeconds,
    VaultBridgeStatus? Status);

public interface IVaultBridge
{
    bool IsSupported { get; }
    Task<VaultBridgeStatus> QueryStatusAsync(CancellationToken ct = default);
    Task<VaultCommandResult> UnlockAsync(string password, CancellationToken ct = default);
    Task<VaultCommandResult> LockAsync(CancellationToken ct = default);
    Task<VaultCommandResult> ResetPasswordWithTotpAsync(string totpCode, string newPassword, CancellationToken ct = default);
    int GetIdleTimeoutMinutes();
    void SetIdleTimeoutMinutes(int minutes);
    Task<bool> IsPathLockedAsync(string archivePath, CancellationToken ct = default);
}
