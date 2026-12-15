using PicHarbor.AppServices.IPhoneSync;
using PicHarbor.Gui.Config;

namespace PicHarbor.Gui.Services;

internal sealed class WpfIPhoneSyncConfigStore : IIPhoneSyncConfigStore
{
    public static WpfIPhoneSyncConfigStore Instance { get; } = new();

    public IPhoneAutoCompleteSettings LoadAutoCompleteSettings()
    {
        AppConfig config = AppSettings.Load();
        return new IPhoneAutoCompleteSettings(
            config.AutoCompleteLivePhotoPair,
            config.AutoCompleteAaeSidecar,
            config.AutoCompleteRawJpg);
    }
}
