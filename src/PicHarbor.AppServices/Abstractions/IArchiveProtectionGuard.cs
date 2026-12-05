namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// Verifies and registers archive protection (e.g. App Lock / Vault on Windows) before writing to an archive root.
/// </summary>
public interface IArchiveProtectionGuard
{
    /// <summary>
    /// Confirms the archive root is properly protected and unlocked for writing.
    /// </summary>
    /// <param name="archiveRoot">Archive root directory path.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns><c>true</c> if backup may proceed; <c>false</c> if protection could not be confirmed.</returns>
    Task<bool> EnsureArchiveProtectionAsync(string archiveRoot, CancellationToken cancellationToken = default);
}
