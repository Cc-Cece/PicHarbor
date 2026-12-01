namespace PicHarbor.AppServices.GooglePhotos;

/// <summary>
/// Persistence abstraction for Google Photos sync settings and credentials.
/// </summary>
public interface IGooglePhotosConfigStore
{
    /// <summary>Loads the persisted Google Photos configuration snapshot.</summary>
    GooglePhotosConfigSnapshot Load();

    /// <summary>Persists the Google Photos configuration snapshot using read-modify-write semantics.</summary>
    void Save(GooglePhotosConfigSnapshot snapshot);

    /// <summary>Clears persisted Google Photos credentials and account email.</summary>
    void ClearCredentials();
}
