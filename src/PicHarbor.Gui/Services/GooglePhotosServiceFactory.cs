using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.GooglePhotos;

namespace PicHarbor.Gui.Services;

/// <summary>
/// Bundles UI-independent services required by <see cref="ViewModels.GooglePhotosSyncViewModel"/>.
/// </summary>
public sealed class GooglePhotosServices
{
    public required IUiDispatcher Dispatcher { get; init; }
    public required IStringLocalizer Localizer { get; init; }
    public required IUpdateWorkGate UpdateWorkGate { get; init; }
    public required IGooglePhotosConfigStore ConfigStore { get; init; }
    public required IGooglePhotosDialogService DialogService { get; init; }
    public required GooglePhotosScopeService ScopeService { get; init; }
    public required GooglePhotosSessionService SessionService { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public static GooglePhotosServices CreateWpfDefault()
    {
        var localizer = WpfStringLocalizer.Instance;
        var updateGate = WpfUpdateWorkGate.Instance;
        return new GooglePhotosServices
        {
            Dispatcher = WpfUiDispatcher.Instance,
            Localizer = localizer,
            UpdateWorkGate = updateGate,
            ConfigStore = WpfGooglePhotosConfigStore.Instance,
            DialogService = WpfGooglePhotosDialogService.Instance,
            ScopeService = new GooglePhotosScopeService(),
            SessionService = new GooglePhotosSessionService(
                new GooglePhotosEngineAdapter(),
                updateGate,
                localizer),
            TimeProvider = TimeProvider.System,
        };
    }
}
