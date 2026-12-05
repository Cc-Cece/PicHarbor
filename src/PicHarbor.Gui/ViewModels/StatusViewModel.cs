using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;
using PicHarbor.Core.Util;

namespace PicHarbor.Gui.ViewModels;

public class DeviceHistoryItem
{
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Udid { get; set; } = string.Empty;
    public string LastSeen { get; set; } = string.Empty;
    public string? HardwareSerial { get; set; }
    public string? DeviceType { get; set; }
    public string? DeviceCode { get; set; }
    public bool IsTemporary { get; set; }
    public bool IsIPhone { get; set; }
    public bool NeedsIdentityUpdate { get; set; }
    public bool PendingAutoInherit { get; set; }
    public string? LegacyPhCode { get; set; }
    public bool HasDeviceCode => !string.IsNullOrWhiteSpace(DeviceCode);
}

public partial class StatusViewModel : ObservableObject
{
    [ObservableProperty]
    private int totalFiles = 0;

    [ObservableProperty]
    private int itemCount = 0;

    [ObservableProperty]
    private string totalSizeText = "0 B";

    [ObservableProperty]
    private int photosCount = 0;

    [ObservableProperty]
    private int standalonePhotosCount = 0;

    [ObservableProperty]
    private int livePhotosCount = 0;

    [ObservableProperty]
    private int videosCount = 0;

    [ObservableProperty]
    private int standaloneVideosCount = 0;

    [ObservableProperty]
    private int liveMotionVideosCount = 0;

    [ObservableProperty]
    private int screenshotsCount = 0;

    [ObservableProperty]
    private int auxiliaryFilesCount = 0;

    [ObservableProperty]
    private string lastBackupTime = "N/A";

    [ObservableProperty]
    private string databasePath = MainViewModel.DefaultArchivePath;

    public ObservableCollection<DeviceHistoryItem> Devices { get; } = new();

    [RelayCommand]
    public void OpenDeviceHistory(DeviceHistoryItem? item)
    {
        if (item is null) return;
        var mainWindow = Application.Current.MainWindow;
        var dialog = new DeviceBackupHistoryDialog(DatabasePath, item);
        dialog.Owner = mainWindow;

        if (mainWindow is MainWindow win)
        {
            win.ShowModalDim();
            try
            {
                dialog.ShowDialog();
            }
            finally
            {
                win.HideModalDim();
            }
        }
        else
        {
            dialog.ShowDialog();
        }

        if (dialog.IdentityUpdated)
        {
            _ = RefreshStatsAsync();
        }
    }

    [ObservableProperty]
    private bool isRefreshing = false;

    [RelayCommand]
    public async Task RefreshStatsAsync()
    {
        if (IsRefreshing) return;
        if (string.IsNullOrWhiteSpace(DatabasePath) || !Directory.Exists(DatabasePath))
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            DeviceIdentityService.TryInheritLegacyIPhonesInDatabase(DatabasePath);
            ArchiveSummaryStats stats = await ArchiveRepository.GetStatsAsync(DatabasePath).ConfigureAwait(false);

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                await dispatcher.InvokeAsync(() => ApplyStats(stats));
            }
            else
            {
                ApplyStats(stats);
            }
        }
        catch (FileNotFoundException)
        {
            // Archive database not created yet
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error reading archive stats: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void ApplyStats(ArchiveSummaryStats stats)
    {
        TotalFiles = stats.TotalFiles;
        ItemCount = stats.ItemCount;
        TotalSizeText = ByteSize.Humanize(stats.TotalBytes);
        PhotosCount = stats.PhotosCount;
        StandalonePhotosCount = stats.StandalonePhotosCount;
        LivePhotosCount = stats.LivePhotosCount;
        VideosCount = stats.VideosCount;
        StandaloneVideosCount = stats.StandaloneVideosCount;
        LiveMotionVideosCount = stats.LiveMotionVideosCount;
        ScreenshotsCount = stats.ScreenshotsCount;
        AuxiliaryFilesCount = stats.AuxiliaryFilesCount;
        LastBackupTime = stats.LastBackupTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "N/A";

        Devices.Clear();
        foreach (DeviceRecord dev in stats.Devices)
        {
            string? validCode = DeviceCodeIdentity.IsValidDeviceCode(dev.DeviceCode) ? dev.DeviceCode : null;
            bool isIPhone = DeviceIdentityService.IsIPhonePlatform(dev.DeviceType, dev.Udid);
            bool needsUpdate = DeviceIdentityService.NeedsIdentityUpdate(validCode, dev.IsTemporary, dev.DeviceType, dev.Udid);
            bool pendingAuto = DeviceIdentityService.IsPendingIPhoneAutoInherit(validCode, dev.IsTemporary, dev.DeviceType, dev.Udid);

            Devices.Add(new DeviceHistoryItem
            {
                Name = dev.Name ?? "Unknown Device",
                Model = dev.Model ?? "Unknown Model",
                Udid = dev.Udid,
                LastSeen = dev.LastSeen?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "N/A",
                HardwareSerial = dev.HardwareSerial,
                DeviceType = dev.DeviceType,
                DeviceCode = validCode,
                IsTemporary = dev.IsTemporary,
                IsIPhone = isIPhone,
                NeedsIdentityUpdate = needsUpdate,
                PendingAutoInherit = pendingAuto,
                LegacyPhCode = dev.LegacyPhCode
            });
        }
    }
}
