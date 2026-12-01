using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Threading;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;

namespace PicHarbor.AppServices.Scope;

/// <summary>
/// Shared subfolder-tree builder and journal selection store used by iPhone Restore,
/// Android Sync, and Google Photos Upload.
/// </summary>
public static class SubfolderTreeService
{
    /// <summary>Sentinel row persisted when the user intentionally unchecks every folder.</summary>
    public const string NoneSentinel = "__PicHarborSelectionNone__";

    /// <summary>
    /// Builds the multi-level directory tree from manifest destination paths (defaulting all nodes checked).
    /// Excludes archive-root files and dot-prefixed segments (e.g. <c>.AppleSync</c>).
    /// </summary>
    public static List<SubfolderTreeNode> BuildTree(IEnumerable<string> destPaths)
    {
        var roots = new List<SubfolderTreeNode>();
        var index = new Dictionary<string, SubfolderTreeNode>(StringComparer.OrdinalIgnoreCase);

        foreach (string destPath in destPaths)
        {
            string normalized = destPath.Replace('\\', '/');
            string? dir = Path.GetDirectoryName(normalized)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(dir))
            {
                continue;
            }

            string[] segments = dir.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(s => s.StartsWith('.')))
            {
                continue;
            }

            SubfolderTreeNode? current = null;
            string path = string.Empty;
            foreach (string segment in segments)
            {
                path = path.Length == 0 ? segment : path + "/" + segment;
                if (!index.TryGetValue(path, out SubfolderTreeNode? node))
                {
                    node = new SubfolderTreeNode(segment, path);
                    index[path] = node;
                    (current?.Children ?? roots).Add(node);
                }

                current = node;
            }
        }

        foreach (SubfolderTreeNode root in roots)
        {
            root.SetDescendants(true);
        }

        return roots;
    }

    /// <summary>Collects the <c>RelativePath</c> of every fully-checked node in the tree.</summary>
    public static HashSet<string> CollectSelected(IEnumerable<SubfolderTreeNode> roots)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(SubfolderTreeNode node)
        {
            if (node.IsChecked == true)
            {
                result.Add(node.RelativePath);
            }

            foreach (SubfolderTreeNode child in node.Children)
            {
                Walk(child);
            }
        }

        foreach (SubfolderTreeNode root in roots)
        {
            Walk(root);
        }

        return result;
    }

    /// <summary>
    /// Builds the subfolder tree from the archive library manifest and restores any previously persisted selection.
    /// </summary>
    public static List<SubfolderTreeNode> LoadAndRestore(string archivePath, string scopeKind, string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return [];
        }

        using var journal = TransferJournal.OpenReadOnly(archivePath);
        IReadOnlyList<ManifestEntry> manifest = ArchiveRepository.ReadLibraryManifest(archivePath);
        List<SubfolderTreeNode> roots = BuildTree(manifest.Select(m => m.DestPath));
        if (roots.Count == 0)
        {
            return roots;
        }

        HashSet<string> stored = journal.GetScopeSubfolderSelections(scopeKind, deviceKey);
        if (stored.Count > 0)
        {
            foreach (SubfolderTreeNode root in roots)
            {
                root.RestoreFromStored(stored);
            }
        }

        return roots;
    }

    /// <summary>Persists the checked subfolder selection set into the archive journal.</summary>
    public static void SaveSelections(
        string archivePath,
        string scopeKind,
        string deviceKey,
        IReadOnlyCollection<string> selectedPaths)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using var journal = TransferJournal.Open(archivePath);
        IEnumerable<string> payload = selectedPaths.Count == 0 ? [NoneSentinel] : selectedPaths;
        journal.SetScopeSubfolderSelections(scopeKind, deviceKey, payload);
    }
}

/// <summary>
/// Platform-neutral debounced persistence coordinator for subfolder-tree checked selections.
/// Replaces WPF <c>DispatcherTimer</c> with <see cref="DebouncedAction"/> (<see cref="TimeProvider"/>).
/// </summary>
public sealed class DebouncedScopeSelectionCoordinator : IDisposable
{
    /// <summary>Default 300 ms debounce interval matching the existing UI behavior.</summary>
    public static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(300);

    private readonly Func<string> scopeKindProvider;
    private readonly Func<string> deviceKeyProvider;
    private readonly Func<IReadOnlyCollection<string>> selectedPathsProvider;
    private readonly DebouncedAction saveDebouncer;

    private string? loadedArchivePath;
    private bool hasLiveTree;

    /// <summary>Creates a debounced subfolder-selection persistence coordinator.</summary>
    public DebouncedScopeSelectionCoordinator(
        Func<string> scopeKindProvider,
        Func<string> deviceKeyProvider,
        Func<IReadOnlyCollection<string>> selectedPathsProvider,
        TimeProvider? timeProvider = null,
        IUiDispatcher? dispatcher = null,
        TimeSpan? debounceDelay = null)
    {
        this.scopeKindProvider = scopeKindProvider;
        this.deviceKeyProvider = deviceKeyProvider;
        this.selectedPathsProvider = selectedPathsProvider;
        saveDebouncer = new DebouncedAction(
            debounceDelay ?? DefaultDebounceDelay,
            Flush,
            timeProvider,
            dispatcher);
    }

    /// <summary>
    /// Flushes any pending selection for the previous archive, loads and restores the tree for
    /// <paramref name="archivePath"/>, and marks the coordinator live when the tree is non-empty.
    /// </summary>
    public List<SubfolderTreeNode> ReloadForArchive(string archivePath)
    {
        Flush();
        Invalidate();

        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return [];
        }

        List<SubfolderTreeNode> roots = SubfolderTreeService.LoadAndRestore(
            archivePath,
            scopeKindProvider(),
            deviceKeyProvider());

        loadedArchivePath = archivePath;
        hasLiveTree = roots.Count > 0;
        return roots;
    }

    /// <summary>Schedules a debounced journal write; safe to call on every checkbox toggle.</summary>
    public void ScheduleSave() => saveDebouncer.Trigger();

    /// <summary>Marks the currently tracked tree as dead; subsequent flushes become no-ops.</summary>
    public void Invalidate()
    {
        saveDebouncer.Cancel();
        loadedArchivePath = null;
        hasLiveTree = false;
    }

    /// <summary>Immediately writes the current selection to the journal it was loaded from, if live.</summary>
    public void Flush()
    {
        saveDebouncer.Cancel();
        string? path = loadedArchivePath;
        if (!hasLiveTree || string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        try
        {
            SubfolderTreeService.SaveSelections(
                path,
                scopeKindProvider(),
                deviceKeyProvider(),
                selectedPathsProvider());
        }
        catch
        {
            // Best-effort persistence: a failed write must never break the UI flow.
        }
    }

    /// <inheritdoc />
    public void Dispose() => saveDebouncer.Dispose();
}
