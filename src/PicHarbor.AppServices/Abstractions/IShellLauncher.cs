namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// Platform/UI abstraction for opening folders in the OS file manager.
/// </summary>
public interface IShellLauncher
{
    /// <summary>Opens the specified folder path in the OS file manager (creating it if necessary).</summary>
    /// <param name="path">Target folder path.</param>
    void OpenFolder(string path);
}
