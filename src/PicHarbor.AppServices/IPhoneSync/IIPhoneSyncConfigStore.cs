namespace PicHarbor.AppServices.IPhoneSync;

/// <summary>
/// Configuration reader for iPhone sync auto-completion preferences.
/// </summary>
public interface IIPhoneSyncConfigStore
{
    /// <summary>Loads the active auto-completion flags.</summary>
    IPhoneAutoCompleteSettings LoadAutoCompleteSettings();
}
