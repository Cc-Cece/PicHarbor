namespace PicHarbor.Core.Platform;

/// <summary>
/// Platform abstraction for restricting a temporary directory to the current OS user.
/// </summary>
public interface ISecureDirectoryEnforcer
{
    /// <summary>
    /// Applies owner-only permissions to an existing directory.
    /// </summary>
    /// <param name="directory">Path to the directory to restrict.</param>
    void RestrictToCurrentUser(string directory);
}

/// <summary>
/// Unix/POSIX secure directory enforcer applying mode <c>0700</c> (<c>rwx------</c>).
/// </summary>
public sealed class UnixSecureDirectoryEnforcer : ISecureDirectoryEnforcer
{
    /// <inheritdoc />
    public void RestrictToCurrentUser(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
