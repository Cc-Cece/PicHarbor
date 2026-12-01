using System.Collections.ObjectModel;
using PicHarbor.AppServices.Scope;
using PicHarbor.Gui.Services;
using PicHarbor.Gui.ViewModels;

namespace PicHarbor.Gui.Util;

/// <summary>
/// Thin WPF adapter over <see cref="DebouncedScopeSelectionCoordinator"/> (platform-neutral 300 ms debounce;
/// no WPF <c>DispatcherTimer</c>). Shared by iPhone Restore, Android Sync, and Google Photos Upload.
/// </summary>
public sealed class ScopeSelectionPersistence : IDisposable
{
    /// <summary>Stored row that represents an intentionally empty selection (subfolder filter off).</summary>
    public const string NoneSentinel = SubfolderTreeService.NoneSentinel;

    private readonly DebouncedScopeSelectionCoordinator coordinator;

    public ScopeSelectionPersistence(
        Func<string?> archivePathProvider,
        Func<string> scopeKindProvider,
        Func<string> deviceKeyProvider,
        Func<ObservableCollection<SubfolderNodeViewModel>> treeProvider)
    {
        _ = archivePathProvider;
        coordinator = new DebouncedScopeSelectionCoordinator(
            scopeKindProvider,
            deviceKeyProvider,
            () => SubfolderTreeBuilder.CollectSelected(treeProvider()),
            TimeProvider.System,
            WpfUiDispatcher.Instance);
    }

    /// <summary>
    /// Flushes previous selections, loads and restores the subfolder tree for <paramref name="archivePath"/>,
    /// populates <paramref name="target"/>, and wires each root's check-changed callback.
    /// </summary>
    public void ReloadTree(
        string archivePath,
        ObservableCollection<SubfolderNodeViewModel> target,
        Action onCheckedChanged)
    {
        target.Clear();
        try
        {
            List<SubfolderTreeNode> nodes = coordinator.ReloadForArchive(archivePath);
            ObservableCollection<SubfolderNodeViewModel> vms = SubfolderTreeBuilder.MapToViewModels(nodes);
            foreach (SubfolderNodeViewModel root in vms)
            {
                root.OnCheckedChanged = () =>
                {
                    onCheckedChanged();
                    ScheduleSave();
                };
                target.Add(root);
            }
        }
        catch
        {
            coordinator.Invalidate();
        }
    }

    public void ScheduleSave() => coordinator.ScheduleSave();

    public void Invalidate() => coordinator.Invalidate();

    public void Flush() => coordinator.Flush();

    public void Dispose() => coordinator.Dispose();
}
