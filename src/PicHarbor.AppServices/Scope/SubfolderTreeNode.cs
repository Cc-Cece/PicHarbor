namespace PicHarbor.AppServices.Scope;

/// <summary>
/// Pure, UI-independent node of the multi-level archive subfolder tree shared across
/// iPhone Restore, Android Sync, and Google Photos Upload.
/// </summary>
public sealed class SubfolderTreeNode
{
    /// <summary>Last path segment display name (e.g. <c>2026-01</c>).</summary>
    public string Name { get; }

    /// <summary>Full relative directory path with <c>'/'</c> separators (e.g. <c>2026/2026-01</c>).</summary>
    public string RelativePath { get; }

    /// <summary>Child directory nodes.</summary>
    public List<SubfolderTreeNode> Children { get; } = [];

    /// <summary>Three-state selection (<c>true</c> = all checked, <c>false</c> = none, <c>null</c> = mixed).</summary>
    public bool? IsChecked { get; set; }

    /// <summary>Creates a subfolder tree node.</summary>
    public SubfolderTreeNode(string name, string relativePath)
    {
        Name = name;
        RelativePath = relativePath;
    }

    /// <summary>Sets this node and all descendants to <paramref name="state"/>.</summary>
    public void SetDescendants(bool state)
    {
        IsChecked = state;
        foreach (SubfolderTreeNode child in Children)
        {
            child.SetDescendants(state);
        }
    }

    /// <summary>
    /// Restores this subtree's checked state from a persisted set of checked paths.
    /// Leaves take their state from the set; parents are recomputed from their children.
    /// </summary>
    public void RestoreFromStored(HashSet<string> storedCheckedPaths)
    {
        foreach (SubfolderTreeNode child in Children)
        {
            child.RestoreFromStored(storedCheckedPaths);
        }

        if (Children.Count == 0)
        {
            IsChecked = storedCheckedPaths.Contains(RelativePath);
        }
        else
        {
            IsChecked = Children.All(c => c.IsChecked == true)
                ? true
                : Children.All(c => c.IsChecked == false)
                    ? false
                    : null;
        }
    }
}
