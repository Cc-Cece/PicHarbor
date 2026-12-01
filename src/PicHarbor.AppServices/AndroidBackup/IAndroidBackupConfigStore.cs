namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Persistence abstraction for Android Backup configuration and backup verification flags.
/// </summary>
public interface IAndroidBackupConfigStore
{
    /// <summary>Loads the current Android Backup configuration snapshot.</summary>
    AndroidBackupConfigSnapshot Load();

    /// <summary>Saves the supplied Android Backup configuration snapshot using read-modify-write semantics.</summary>
    void Save(AndroidBackupConfigSnapshot snapshot);

    /// <summary>Loads the active backup verification and deleted-photo policy flags.</summary>
    BackupVerificationSettings LoadVerificationSettings();
}
