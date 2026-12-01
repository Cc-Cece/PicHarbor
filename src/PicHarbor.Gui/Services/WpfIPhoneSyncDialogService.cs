using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PicHarbor.AppServices.IPhoneSync;

namespace PicHarbor.Gui.Services;

internal sealed class WpfIPhoneSyncDialogService : IIPhoneSyncDialogService
{
    public static WpfIPhoneSyncDialogService Instance { get; } = new();

    public string[]? PickMediaFiles(string title, string filter, string? initialDirectory)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = title,
            Filter = filter,
        };

        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }

        return dialog.ShowDialog() == true ? dialog.FileNames : null;
    }

    public string[]? GetClipboardFiles() =>
        Clipboard.ContainsFileDropList()
            ? Clipboard.GetFileDropList().Cast<string>().ToArray()
            : null;

    public string? PickSyncFolder(string title, string initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = initialDirectory,
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void ShowWarning(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void LaunchAppleDevices(Action<string> onLog)
    {
        try
        {
            Process.Start(new ProcessStartInfo("AppleDevices.exe") { UseShellExecute = true });
            onLog("[INFO] 正在唤起 Apple Devices 官方应用...");
        }
        catch (Exception ex)
        {
            onLog($"[WARN] 无法启动 Apple Devices ({ex.Message})，改为打开 Microsoft Store 页面。");
            try
            {
                Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?productid=9NP83LWLPZ9U") { UseShellExecute = true });
            }
            catch (Exception storeEx)
            {
                onLog($"[ERROR] 无法打开 Apple Devices 的商店页面: {storeEx.Message}");
            }
        }
    }

    public void OpenSyncFolder(string folderPath, Action<string> onLog)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(folderPath);
            Process.Start(new ProcessStartInfo("explorer.exe", folderPath) { UseShellExecute = true });
            onLog($"[INFO] 已在资源管理器中打开同步目录: {folderPath}");
        }
        catch (Exception ex)
        {
            onLog($"[ERROR] 打开同步目录失败: {ex.Message}");
        }
    }
}
