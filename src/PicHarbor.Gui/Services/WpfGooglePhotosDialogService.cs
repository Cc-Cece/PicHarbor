using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PicHarbor.AppServices.GooglePhotos;

namespace PicHarbor.Gui.Services;

internal sealed class WpfGooglePhotosDialogService : IGooglePhotosDialogService
{
    public static WpfGooglePhotosDialogService Instance { get; } = new();

    public string? CaptureOAuthCookieViaWebView(string? proxy)
    {
        var loginWindow = new GoogleLoginWindow(proxy)
        {
            Owner = Application.Current?.MainWindow,
        };

        bool? result = loginWindow.ShowDialog();
        return result == true && !string.IsNullOrWhiteSpace(loginWindow.ExtractedToken)
            ? loginWindow.ExtractedToken
            : null;
    }

    public void OpenExternalUrl(string url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true,
        });
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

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

    public string[]? GetClipboardFiles()
    {
        if (!Clipboard.ContainsFileDropList())
        {
            return null;
        }

        var dropList = Clipboard.GetFileDropList();
        var files = new string[dropList.Count];
        dropList.CopyTo(files, 0);
        return files;
    }

    public bool Confirm(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void ShowInfo(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowWarning(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void ShowError(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
}
