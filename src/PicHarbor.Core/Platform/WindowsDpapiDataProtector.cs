using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows DPAPI current-user data protector (<see cref="DataProtectionScope.CurrentUser"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiDataProtector : IUserDataProtector
{
    /// <inheritdoc />
    public bool IsEncrypted => true;

    /// <inheritdoc />
    public byte[] Protect(ReadOnlySpan<byte> plaintext) =>
        ProtectedData.Protect(plaintext.ToArray(), optionalEntropy: null, DataProtectionScope.CurrentUser);

    /// <inheritdoc />
    public byte[] Unprotect(ReadOnlySpan<byte> protectedData) =>
        ProtectedData.Unprotect(protectedData.ToArray(), optionalEntropy: null, DataProtectionScope.CurrentUser);
}
