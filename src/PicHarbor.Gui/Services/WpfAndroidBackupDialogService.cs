using System.Windows;
using Microsoft.Win32;
using PicHarbor.AppServices.AndroidBackup;

namespace PicHarbor.Gui.Services;

internal sealed class WpfAndroidBackupDialogService : IAndroidBackupDialogService
{
    public static WpfAndroidBackupDialogService Instance { get; } = new();

    public string? PickDestinationFolder(string title, string initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = initialDirectory,
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void ShowWarning(string message, string title)
    {
        RunOnUiThread(() => MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    public Task<bool> ConfirmReplaceDeviceIdentityAsync(
        string currentDeviceId,
        string? knownDeviceName,
        int backupSessions,
        CancellationToken cancellationToken = default)
    {
        string message = string.IsNullOrWhiteSpace(knownDeviceName)
            ? string.Format(
                App.GetString(
                    "FmtAndroidIdReplaceUnknown",
                    "当前设备标识：{0}\n\n「生成并绑定」会创建一个【新的】唯一码并覆盖手机上的现有标识。\n\n确定继续吗？"),
                currentDeviceId)
            : string.Format(
                App.GetString(
                    "FmtAndroidIdReplaceKnown",
                    "当前设备标识：{0}\n该标识已在归档库中登记为设备「{1}」，有 {2} 个备份批次。\n\n「生成并绑定」会创建一个【新的】唯一码并覆盖手机上的现有标识，该设备的历史记录将与新码脱钩。\n\n如果只是想连接这台设备，请直接点「完成」——当前标识已经正确。\n\n确定要换码吗？"),
                currentDeviceId,
                knownDeviceName,
                backupSessions);

        bool confirmed = RunOnUiThread(() =>
            MessageBox.Show(
                message,
                App.GetString("MsgBoxTitle", "提示"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes);

        return Task.FromResult(confirmed);
    }

    public Task<string?> PromptArchiveFolderAsync(
        string suggestedName,
        Func<string, Task<string?>> validateAsync,
        CancellationToken cancellationToken = default)
    {
        string? result = RunOnUiThread(() =>
        {
            var dialog = new ArchiveFolderDialog(suggestedName, validateAsync)
            {
                Owner = Application.Current?.MainWindow,
            };

            dialog.ShowDialog();
            return dialog.Confirmed ? dialog.FolderName : null;
        });

        return Task.FromResult(result);
    }

    public Task<bool> RunPairingAsync(AndroidPairingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        bool paired = RunOnUiThread(() =>
        {
            var dialog = new AndroidPairingDialog(
                request.DeviceName,
                request.TargetDeviceId,
                request.Endpoint.Host,
                request.Endpoint.Port,
                request.Endpoint.User,
                request.Endpoint.Password)
            {
                Owner = Application.Current?.MainWindow,
            };

            dialog.ShowDialog();
            return dialog.IsPaired;
        });

        return Task.FromResult(paired);
    }

    private static T RunOnUiThread<T>(Func<T> func)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return func();
        }

        return dispatcher.Invoke(func);
    }
}
