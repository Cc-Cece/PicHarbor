using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PicHarbor.Gui.ViewModels;

namespace PicHarbor.Gui;

public partial class StorageStatsHelpDialog : Window
{
    private Border? highlightedRow;

    public StorageStatsHelpDialog(StatusViewModel statusVm, string? freeSpaceText, string? highlightKey = null)
    {
        InitializeComponent();

        int mediaTotal = statusVm.ItemCount;
        int totalFiles = statusVm.TotalFiles;
        int photos = statusVm.StandalonePhotosCount;
        int livePhotos = statusVm.LivePhotosCount;
        int videos = statusVm.StandaloneVideosCount;
        int screenshots = statusVm.ScreenshotsCount;
        int liveMotion = statusVm.LiveMotionVideosCount;
        int auxiliary = statusVm.AuxiliaryFilesCount;
        string totalSize = statusVm.TotalSizeText;
        string freeSpace = string.IsNullOrWhiteSpace(freeSpaceText) ? "—" : freeSpaceText;

        string unitItem = App.GetString("UnitItem", "项");
        FormulaMediaNumbersText.Text = $"{mediaTotal:N0} = {photos:N0} + {livePhotos:N0} + {videos:N0} + {screenshots:N0}";
        FormulaFilesNumbersText.Text = $"{totalFiles:N0} = {mediaTotal:N0} + {liveMotion:N0} + {auxiliary:N0}";

        var entries = new (string Key, string Label, string Value, string Desc)[]
        {
            ("media", App.GetString("StatMediaItems", "媒体总数"), $"{mediaTotal:N0} {unitItem}", App.GetString("TipStatMediaTotal", "")),
            ("files", App.GetString("StatTotalFiles", "总文件数"), $"{totalFiles:N0}", App.GetString("TipStatFileTotal", "")),
            ("photos", App.GetString("StatStandalonePhotos", "相片"), $"{photos:N0}", App.GetString("TipStatStandalonePhotos", "")),
            ("livePhotos", App.GetString("StatLivePhotos", "实况相片（组）"), $"{livePhotos:N0}", App.GetString("TipStatLivePhotos", "")),
            ("videos", App.GetString("StatStandaloneVideos", "影片"), $"{videos:N0}", App.GetString("TipStatStandaloneVideos", "")),
            ("screenshots", App.GetString("StatScreenshots", "截图"), $"{screenshots:N0}", App.GetString("TipStatScreenshots", "")),
            ("auxiliary", App.GetString("StatAuxiliaryFiles", "附属档"), $"{auxiliary:N0}", App.GetString("TipStatAuxiliaryFiles", "")),
            ("totalSize", App.GetString("ArchivedTotalSize", "图库总大小"), totalSize, App.GetString("TipStatTotalSize", "")),
            ("freeSpace", App.GetString("DiskFreeSpace", "磁盘可用空间"), freeSpace, App.GetString("TipStatFreeSpace", ""))
        };

        foreach (var entry in entries)
        {
            bool isTarget = !string.IsNullOrWhiteSpace(highlightKey)
                && string.Equals(entry.Key, highlightKey, StringComparison.OrdinalIgnoreCase);

            var border = new Border
            {
                Background = isTarget ? new SolidColorBrush(Color.FromRgb(0xFE, 0xF9, 0xC3)) : Brushes.White,
                BorderBrush = isTarget
                    ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
                    : new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                BorderThickness = new Thickness(isTarget ? 1.5 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8),
                Tag = entry.Key
            };

            var stack = new StackPanel();
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelBlock = new TextBlock
            {
                Text = entry.Label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(labelBlock, 0);

            var valueBlock = new TextBlock
            {
                Text = entry.Value,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valueBlock, 1);

            topRow.Children.Add(labelBlock);
            topRow.Children.Add(valueBlock);

            var descBlock = new TextBlock
            {
                Text = entry.Desc,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };

            stack.Children.Add(topRow);
            stack.Children.Add(descBlock);
            border.Child = stack;
            ItemsPanel.Children.Add(border);

            if (isTarget)
            {
                highlightedRow = border;
            }
        }

        Loaded += (_, _) =>
        {
            if (highlightedRow is not null)
            {
                highlightedRow.BringIntoView();
            }
        };
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
