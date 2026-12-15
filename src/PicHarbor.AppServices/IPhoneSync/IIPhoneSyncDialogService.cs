namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// UI-independent dialog, file-picker, clipboard, and external-app launcher interactions for iPhone Sync.
/// </summary>
public interface IIPhoneSyncDialogService
{
    /// <summary>Opens a multi-select media file picker dialog and returns chosen paths, or <c>null</c> if cancelled.</summary>
    string[]? PickMediaFiles(string title, string filter, string? initialDirectory);

    /// <summary>Reads any file-drop paths currently stored on the clipboard.</summary>
    string[]? GetClipboardFiles();

    /// <summary>Opens a folder picker for selecting a custom iPhone sync folder.</summary>
    string? PickSyncFolder(string title, string initialDirectory);

    /// <summary>Displays a warning message dialog.</summary>
    void ShowWarning(string message, string title);

    /// <summary>Attempts to launch the Apple Devices app (falling back to its Microsoft Store page on Windows).</summary>
    void LaunchAppleDevices(Action<string> onLog);

    /// <summary>Ensures the sync folder exists and opens it in the OS file explorer.</summary>
    void OpenSyncFolder(string folderPath, Action<string> onLog);
}
