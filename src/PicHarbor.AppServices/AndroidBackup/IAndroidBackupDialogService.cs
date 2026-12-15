namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// UI-independent dialog and prompt interactions required by the Android Backup workflow.
/// </summary>
public interface IAndroidBackupDialogService
{
    /// <summary>Prompts the user to pick a destination folder, or returns <c>null</c> if cancelled.</summary>
    string? PickDestinationFolder(string title, string initialDirectory);

    /// <summary>Displays a warning message to the user.</summary>
    void ShowWarning(string message, string title);

    /// <summary>
    /// Prompts the user to confirm replacing an existing device identifier with a newly generated one.
    /// </summary>
    Task<bool> ConfirmReplaceDeviceIdentityAsync(
        string currentDeviceId,
        string? knownDeviceName,
        int backupSessions,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Prompts the user to confirm the one-time archive subfolder name for a new Android device.
    /// Returns the confirmed folder name, or <c>null</c> if cancelled.
    /// </summary>
    Task<string?> PromptArchiveFolderAsync(
        string suggestedName,
        Func<string, Task<string?>> validateAsync,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the interactive device pairing flow and returns <c>true</c> if pairing succeeded or was already paired.
    /// </summary>
    Task<bool> RunPairingAsync(AndroidPairingRequest request, CancellationToken cancellationToken = default);
}
