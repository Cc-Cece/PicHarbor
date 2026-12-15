using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.IPhoneSync;

namespace PicHarbor.Gui.Services;

/// <summary>
/// Bundles UI-independent services required by <see cref="ViewModels.IPhoneSyncViewModel"/>.
/// </summary>
public sealed class IPhoneSyncServices
{
    public required IUiDispatcher Dispatcher { get; init; }
    public required IStringLocalizer Localizer { get; init; }
    public required IUpdateWorkGate UpdateWorkGate { get; init; }
    public required IIPhoneSyncConfigStore ConfigStore { get; init; }
    public required IIPhoneSyncDialogService DialogService { get; init; }
    public required IPhoneSyncScopeService ScopeService { get; init; }
    public required IPhoneSyncSessionService SessionService { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public static IPhoneSyncServices CreateWpfDefault()
    {
        var updateGate = WpfUpdateWorkGate.Instance;
        return new IPhoneSyncServices
        {
            Dispatcher = WpfUiDispatcher.Instance,
            Localizer = WpfStringLocalizer.Instance,
            UpdateWorkGate = updateGate,
            ConfigStore = WpfIPhoneSyncConfigStore.Instance,
            DialogService = WpfIPhoneSyncDialogService.Instance,
            ScopeService = new IPhoneSyncScopeService(),
            SessionService = new IPhoneSyncSessionService(new IPhoneSyncEngineAdapter(), updateGate),
            TimeProvider = TimeProvider.System,
        };
    }
}
