using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;

namespace PicHarbor.Gui.Services;

/// <summary>
/// Bundles all UI-independent services required by <see cref="ViewModels.AndroidBackupViewModel"/>.
/// </summary>
public sealed class AndroidBackupServices
{
    public required IUiDispatcher Dispatcher { get; init; }
    public required IStringLocalizer Localizer { get; init; }
    public required IShellLauncher ShellLauncher { get; init; }
    public required IUpdateWorkGate UpdateWorkGate { get; init; }
    public required IAndroidBackupConfigStore ConfigStore { get; init; }
    public required IAndroidBackupDialogService DialogService { get; init; }
    public required AndroidArchiveFolderResolver ArchiveFolderResolver { get; init; }
    public required AndroidDeviceIdentityCoordinator IdentityCoordinator { get; init; }
    public required AndroidBackupOrchestrator Orchestrator { get; init; }
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public static AndroidBackupServices CreateWpfDefault()
    {
        var sessionFactory = new FtpAndroidSessionFactory();
        var repository = new ArchiveDeviceRepository();
        var localizer = WpfStringLocalizer.Instance;
        var dialogs = WpfAndroidBackupDialogService.Instance;
        var configStore = WpfAndroidBackupConfigStore.Instance;
        var updateGate = WpfUpdateWorkGate.Instance;

        return new AndroidBackupServices
        {
            Dispatcher = WpfUiDispatcher.Instance,
            Localizer = localizer,
            ShellLauncher = WpfShellLauncher.Instance,
            UpdateWorkGate = updateGate,
            ConfigStore = configStore,
            DialogService = dialogs,
            ArchiveFolderResolver = new AndroidArchiveFolderResolver(repository, dialogs, localizer),
            IdentityCoordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs),
            Orchestrator = new AndroidBackupOrchestrator(
                sessionFactory,
                configStore,
                WpfArchiveProtectionGuard.Instance,
                WpfDeletedPhotoDecisionPolicy.Instance,
                updateGate,
                localizer),
            TimeProvider = TimeProvider.System,
        };
    }
}
