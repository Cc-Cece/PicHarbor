using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Vault;

/// <summary>
/// Cross-platform-safe bridge to the Windows <c>PicHarbor.Vault</c> named pipe service (<c>\\.\pipe\PicHarborVault</c>).
/// On non-Windows platforms, reports <see cref="IsSupported"/> = <c>false</c> without referencing Windows-only assemblies.
/// </summary>
public sealed class WindowsVaultBridge(ServerSettingsStore settingsStore) : IVaultBridge
{
    private const string PipeName = "PicHarborVault";
    private const string LocalSystemSid = "S-1-5-18";
    private const int ConnectTimeoutMs = 3000;
    private const int ResponseTimeoutMs = 15000;
    private const int PermissionTimeoutMs = 120000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool IsSupported => OperatingSystem.IsWindows();

    public int GetIdleTimeoutMinutes() =>
        Math.Clamp(settingsStore.Snapshot().Preferences?.VaultIdleTimeoutMinutes ?? 0, 0, 1440);

    public void SetIdleTimeoutMinutes(int minutes)
    {
        int clamped = Math.Clamp(minutes, 0, 1440);
        settingsStore.Update(s => s with
        {
            Preferences = (s.Preferences ?? new ServerPreferences()) with
            {
                VaultIdleTimeoutMinutes = clamped
            }
        });
    }

    public async Task<VaultBridgeStatus> QueryStatusAsync(CancellationToken ct = default)
    {
        int idleMinutes = GetIdleTimeoutMinutes();
        if (!IsSupported)
        {
            return UnsupportedStatus(idleMinutes);
        }

        PipeVaultResponse? resp = await SendAsync(new PipeVaultRequest { Command = "QueryStatus" }, ResponseTimeoutMs, ct);
        if (resp is not { Ok: true, Status: not null })
        {
            return UnavailableStatus(idleMinutes);
        }

        if (!string.IsNullOrEmpty(resp.Status.ServerSid)
            && !string.Equals(resp.Status.ServerSid, LocalSystemSid, StringComparison.OrdinalIgnoreCase))
        {
            return UnavailableStatus(idleMinutes);
        }

        return ToBridgeStatus(resp.Status, resp.LockoutSeconds ?? 0, idleMinutes);
    }

    public async Task<VaultCommandResult> UnlockAsync(string password, CancellationToken ct = default)
    {
        if (!IsSupported)
        {
            return new VaultCommandResult(false, "VAULT_UNSUPPORTED_PLATFORM", "Vault is only supported on Windows.", 0, null);
        }

        // Reuse already-running Vault service; only extract & register via UAC if service is not yet running.
        PipeVaultResponse? probe = await SendAsync(new PipeVaultRequest { Command = "QueryStatus" }, ConnectTimeoutMs, ct);
        if (probe is not { Ok: true })
        {
            string dataDir = Path.GetDirectoryName(settingsStore.SettingsPath) ?? "";
            string? vaultExe = Runtime.EmbeddedBundleExtractor.EnsureVaultExecutableExtracted(dataDir);
            if (!string.IsNullOrWhiteSpace(vaultExe))
            {
                Runtime.EmbeddedBundleExtractor.TryRegisterAndStartVaultServiceElevated(vaultExe);
            }
        }

        PipeVaultResponse? resp = await SendAsync(
            new PipeVaultRequest { Command = "Unlock", Password = password, SupportsProgress = true },
            PermissionTimeoutMs,
            ct);

        if (resp is null)
        {
            return new VaultCommandResult(false, "VAULT_SERVICE_UNAVAILABLE", "PicHarbor Vault service is not running.", 0, null);
        }

        if (!resp.Ok)
        {
            return MapFailure(resp, defaultCode: "VAULT_INVALID_PASSWORD");
        }

        VaultBridgeStatus status = await QueryStatusAsync(ct);
        return new VaultCommandResult(true, null, null, 0, status);
    }

    public async Task<VaultCommandResult> LockAsync(CancellationToken ct = default)
    {
        if (!IsSupported)
        {
            return new VaultCommandResult(false, "VAULT_UNSUPPORTED_PLATFORM", "Vault is only supported on Windows.", 0, null);
        }

        PipeVaultResponse? resp = await SendAsync(
            new PipeVaultRequest { Command = "Lock", SupportsProgress = true },
            PermissionTimeoutMs,
            ct);

        if (resp is null)
        {
            return new VaultCommandResult(false, "VAULT_SERVICE_UNAVAILABLE", "PicHarbor Vault service is not running.", 0, null);
        }

        if (!resp.Ok)
        {
            return MapFailure(resp, defaultCode: "VAULT_LOCK_FAILED");
        }

        VaultBridgeStatus status = await QueryStatusAsync(ct);
        return new VaultCommandResult(true, null, null, 0, status);
    }

    public async Task<VaultCommandResult> ResetPasswordWithTotpAsync(string totpCode, string newPassword, CancellationToken ct = default)
    {
        if (!IsSupported)
        {
            return new VaultCommandResult(false, "VAULT_UNSUPPORTED_PLATFORM", "Vault is only supported on Windows.", 0, null);
        }

        PipeVaultResponse? resp = await SendAsync(
            new PipeVaultRequest
            {
                Command = "ResetPasswordWithTotp",
                TotpCode = totpCode,
                NewPassword = newPassword,
                NewPasswordConfirm = newPassword
            },
            ResponseTimeoutMs,
            ct);

        if (resp is null)
        {
            return new VaultCommandResult(false, "VAULT_SERVICE_UNAVAILABLE", "PicHarbor Vault service is not running.", 0, null);
        }

        if (!resp.Ok)
        {
            return MapFailure(resp, defaultCode: "VAULT_INVALID_TOTP");
        }

        VaultBridgeStatus status = await QueryStatusAsync(ct);
        return new VaultCommandResult(true, null, null, 0, status);
    }

    public async Task<bool> IsPathLockedAsync(string archivePath, CancellationToken ct = default)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(archivePath))
        {
            return false;
        }

        VaultBridgeStatus status = await QueryStatusAsync(ct);
        if (!status.ServiceAvailable || !status.HasPassword || status.IsUnlocked)
        {
            return false;
        }

        string normalized = NormalizePath(archivePath);
        foreach (string root in status.ProtectedRoots)
        {
            string normRoot = NormalizePath(root);
            if (normalized.Equals(normRoot, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static VaultCommandResult MapFailure(PipeVaultResponse resp, string defaultCode)
    {
        int lockout = resp.LockoutSeconds ?? 0;
        if (lockout > 0)
        {
            return new VaultCommandResult(false, "VAULT_LOCKED_OUT", resp.Error ?? "Too many failed attempts.", lockout, null);
        }

        string err = resp.Error ?? "";
        string code = defaultCode;
        if (err.Contains("TOTP", StringComparison.OrdinalIgnoreCase) || err.Contains("验证码", StringComparison.OrdinalIgnoreCase))
        {
            code = "VAULT_INVALID_TOTP";
        }
        else if (err.Contains("密码", StringComparison.OrdinalIgnoreCase) || err.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            code = "VAULT_INVALID_PASSWORD";
        }

        return new VaultCommandResult(false, code, string.IsNullOrWhiteSpace(err) ? "Vault operation failed." : err, 0, null);
    }

    private static async Task<PipeVaultResponse?> SendAsync(PipeVaultRequest request, int readTimeoutMs, CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(ConnectTimeoutMs);
            await pipe.ConnectAsync(connectCts.Token);

            string json = JsonSerializer.Serialize(request, JsonOptions) + "\n";
            byte[] payload = Encoding.UTF8.GetBytes(json);
            await pipe.WriteAsync(payload, ct);
            await pipe.FlushAsync(ct);

            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(readTimeoutMs);

            while (true)
            {
                string? line = await reader.ReadLineAsync(readCts.Token);
                if (line is null)
                {
                    return null;
                }

                PipeVaultResponse? resp = JsonSerializer.Deserialize<PipeVaultResponse>(line, JsonOptions);
                if (resp is null)
                {
                    return null;
                }

                if (resp.Pending)
                {
                    continue;
                }

                return resp;
            }
        }
        catch
        {
            return null;
        }
    }

    private static VaultBridgeStatus UnsupportedStatus(int idleMinutes) => new(
        Supported: false,
        ServiceAvailable: false,
        HasPassword: false,
        IsUnlocked: false,
        TotpBound: false,
        ProtectedRoots: [],
        LockoutRemainingSeconds: 0,
        IdleTimeoutMinutes: idleMinutes,
        OperationInProgress: false);

    private static VaultBridgeStatus UnavailableStatus(int idleMinutes) => new(
        Supported: true,
        ServiceAvailable: false,
        HasPassword: false,
        IsUnlocked: false,
        TotpBound: false,
        ProtectedRoots: [],
        LockoutRemainingSeconds: 0,
        IdleTimeoutMinutes: idleMinutes,
        OperationInProgress: false);

    private static VaultBridgeStatus ToBridgeStatus(PipeVaultStatus s, int lockoutSeconds, int idleMinutes) => new(
        Supported: true,
        ServiceAvailable: true,
        HasPassword: s.HasPassword,
        IsUnlocked: s.IsUnlocked,
        TotpBound: s.HasTotp,
        ProtectedRoots: s.RegisteredRoots ?? [],
        LockoutRemainingSeconds: lockoutSeconds,
        IdleTimeoutMinutes: idleMinutes,
        OperationInProgress: s.OperationInProgress);

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim().TrimEnd('\\', '/');
        }
    }

    private sealed class PipeVaultRequest
    {
        [JsonPropertyName("supportsProgress")] public bool SupportsProgress { get; set; }
        [JsonPropertyName("cmd")] public string Command { get; set; } = "";
        [JsonPropertyName("password")] public string? Password { get; set; }
        [JsonPropertyName("newPassword")] public string? NewPassword { get; set; }
        [JsonPropertyName("newPassword2")] public string? NewPasswordConfirm { get; set; }
        [JsonPropertyName("totpCode")] public string? TotpCode { get; set; }
    }

    private sealed class PipeVaultResponse
    {
        [JsonPropertyName("pending")] public bool Pending { get; set; }
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("status")] public PipeVaultStatus? Status { get; set; }
        [JsonPropertyName("lockoutSeconds")] public int? LockoutSeconds { get; set; }
    }

    private sealed class PipeVaultStatus
    {
        [JsonPropertyName("operationInProgress")] public bool OperationInProgress { get; set; }
        [JsonPropertyName("hasPassword")] public bool HasPassword { get; set; }
        [JsonPropertyName("isUnlocked")] public bool IsUnlocked { get; set; }
        [JsonPropertyName("registeredRoots")] public List<string>? RegisteredRoots { get; set; }
        [JsonPropertyName("hasTotp")] public bool HasTotp { get; set; }
        [JsonPropertyName("serverSid")] public string? ServerSid { get; set; }
    }
}
