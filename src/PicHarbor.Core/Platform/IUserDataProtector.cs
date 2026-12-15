namespace PicHarbor.Core.Platform;

/// <summary>
/// Platform abstraction for current-user encryption of local secrets and rebuildable metadata.
/// </summary>
public interface IUserDataProtector
{
    /// <summary>
    /// Gets a value indicating whether payloads are cryptographically protected on this platform.
    /// </summary>
    bool IsEncrypted { get; }

    /// <summary>
    /// Protects plaintext bytes for the current OS user.
    /// </summary>
    /// <param name="plaintext">Raw payload bytes.</param>
    /// <returns>Protected payload bytes.</returns>
    byte[] Protect(ReadOnlySpan<byte> plaintext);

    /// <summary>
    /// Unprotects bytes previously created by <see cref="Protect"/>.
    /// </summary>
    /// <param name="protectedData">Protected payload bytes.</param>
    /// <returns>Recovered plaintext bytes.</returns>
    byte[] Unprotect(ReadOnlySpan<byte> protectedData);
}

/// <summary>
/// Stage-1 non-Windows passthrough protector matching prior non-Windows behavior until Stage-2 Keychain / Secret Service integration.
/// </summary>
public sealed class PassthroughUserDataProtector : IUserDataProtector
{
    /// <inheritdoc />
    public bool IsEncrypted => false;

    /// <inheritdoc />
    public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();

    /// <inheritdoc />
    public byte[] Unprotect(ReadOnlySpan<byte> protectedData) => protectedData.ToArray();
}
