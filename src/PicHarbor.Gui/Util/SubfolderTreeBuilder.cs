using System.Collections.ObjectModel;
using PicHarbor.AppServices.Scope;
using PicHarbor.Gui.ViewModels;

namespace PicHarbor.Gui.Util;

/// <summary>
/// Maps pure <see cref="SubfolderTreeNode"/> hierarchies from <see cref="SubfolderTreeService"/> into
/// WPF-bindable <see cref="SubfolderNodeViewModel"/> collections and collects checked paths back.
/// </summary>
public static class SubfolderTreeBuilder
{
    public static ObservableCollection<SubfolderNodeViewModel> Build(IEnumerable<string> destPaths) =>
        MapToViewModels(SubfolderTreeService.BuildTree(destPaths));

    public static ObservableCollection<SubfolderNodeViewModel> MapToViewModels(IEnumerable<SubfolderTreeNode> roots)
    {
        var result = new ObservableCollection<SubfolderNodeViewModel>();
        foreach (SubfolderTreeNode root in roots)
        {
            result.Add(MapNode(root, parent: null));
        }

        return result;
    }

    public static HashSet<string> CollectSelected(IEnumerable<SubfolderNodeViewModel> roots)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(SubfolderNodeViewModel node)
        {
            if (node.IsChecked == true)
            {
                result.Add(node.RelativePath);
            }

            foreach (SubfolderNodeViewModel child in node.Children)
            {
                Walk(child);
            }
        }

        foreach (SubfolderNodeViewModel root in roots)
        {
            Walk(root);
        }

        return result;
    }

    private static SubfolderNodeViewModel MapNode(SubfolderTreeNode source, SubfolderNodeViewModel? parent)
    {
        var vm = new SubfolderNodeViewModel(source.Name, source.RelativePath, parent);
        foreach (SubfolderTreeNode child in source.Children)
        {
            vm.Children.Add(MapNode(child, vm));
        }

        vm.SetStateSilently(source.IsChecked);
        return vm;
    }
}
