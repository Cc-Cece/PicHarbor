namespace PicHarbor.Core.Platform;

/// <summary>
/// Platform abstraction for moving directories to the operating system's recoverable trash / Recycle Bin.
/// </summary>
public interface IRecycleBinService
{
    /// <summary>
    /// Moves the specified existing directory to the OS Recycle Bin / Trash.
    /// </summary>
    /// <param name="folder">Absolute or relative path to the directory to move.</param>
    void MoveDirectoryToRecycleBin(string folder);
}

/// <summary>
/// Stage-1 non-Windows fallback that fails explicitly instead of performing permanent deletion.
/// </summary>
public sealed class UnsupportedRecycleBinService : IRecycleBinService
{
    /// <inheritdoc />
    public void MoveDirectoryToRecycleBin(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(folder);
        }

        throw new PlatformNotSupportedException(
            "Moving directories to the Recycle Bin / Trash is only implemented on Windows in Stage 1.");
    }
}
