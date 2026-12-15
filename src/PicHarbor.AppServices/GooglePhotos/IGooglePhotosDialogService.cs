namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// UI-independent dialog, login window, file-picker, clipboard, and external-browser interactions for Google Photos sync.
/// </summary>
public interface IGooglePhotosDialogService
{
    /// <summary>Opens the embedded Google sign-in window and returns the captured OAuth cookie token, or <c>null</c> if cancelled.</summary>
    string? CaptureOAuthCookieViaWebView(string? proxy);

    /// <summary>Opens the Google Embedded Setup URL in the user's default browser.</summary>
    void OpenExternalUrl(string url);

    /// <summary>Opens a folder picker dialog and returns the selected path, or <c>null</c> if cancelled.</summary>
    string? PickFolder(string title);

    /// <summary>Opens a multi-select media file picker dialog and returns chosen paths, or <c>null</c> if cancelled.</summary>
    string[]? PickMediaFiles(string title, string filter, string? initialDirectory);

    /// <summary>Reads any file-drop paths currently stored on the clipboard.</summary>
    string[]? GetClipboardFiles();

    /// <summary>Prompts the user with a Yes/No confirmation dialog.</summary>
    bool Confirm(string message, string title);

    /// <summary>Displays an informational message box.</summary>
    void ShowInfo(string message, string title);

    /// <summary>Displays a warning message box.</summary>
    void ShowWarning(string message, string title);

    /// <summary>Displays an error message box.</summary>
    void ShowError(string message, string title);
}
