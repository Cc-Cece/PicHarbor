using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PicHarbor.Gui.Util;

/// <summary>
/// Safe parent-chain traversal for WPF <see cref="DependencyObject"/> trees.
/// <see cref="VisualTreeHelper.GetParent"/> throws <see cref="InvalidOperationException"/> when
/// given a non-Visual <see cref="ContentElement"/> such as <see cref="System.Windows.Documents.Run"/>
/// (which commonly arrives as <c>RoutedEventArgs.OriginalSource</c> for mouse/wheel events over
/// <see cref="System.Windows.Controls.TextBlock"/> inlines).
/// </summary>
internal static class VisualTreeWalk
{
    public static DependencyObject? GetParent(DependencyObject? current)
    {
        if (current is null)
        {
            return null;
        }

        if (current is Visual or Visual3D)
        {
            return VisualTreeHelper.GetParent(current);
        }

        if (current is ContentElement contentElement)
        {
            return ContentOperations.GetParent(contentElement)
                ?? (contentElement as FrameworkContentElement)?.Parent
                ?? LogicalTreeHelper.GetParent(contentElement);
        }

        return LogicalTreeHelper.GetParent(current);
    }

    public static T? FindParent<T>(DependencyObject? child, bool includeSelf = true) where T : DependencyObject
    {
        DependencyObject? current = includeSelf ? child : GetParent(child);
        while (current is not null)
        {
            if (current is T typed)
            {
                return typed;
            }

            current = GetParent(current);
        }

        return null;
    }
}
