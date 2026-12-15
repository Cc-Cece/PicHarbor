using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.Scope;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.Scope;

public sealed class SubfolderTreeServiceTests : IDisposable
{
    private readonly string tempDir;

    public SubfolderTreeServiceTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-scope-tree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildTree_builds_hierarchy_excludes_dotfiles_and_defaults_all_checked()
    {
        List<SubfolderTreeNode> roots = SubfolderTreeService.BuildTree(
        [
            "2026/2026-01/IMG_1.jpg",
            "2026/2026-02/IMG_2.jpg",
            ".AppleSync/iPhone/IMG_3.jpg",
            "root-level.jpg",
            "Pixel/Camera/IMG_4.jpg",
        ]);

        roots.Select(r => r.Name).ShouldBe(["2026", "Pixel"]);
        roots[0].Children.Select(c => c.RelativePath).ShouldBe(["2026/2026-01", "2026/2026-02"]);
        roots.ShouldAllBe(r => r.IsChecked == true);

        HashSet<string> selected = SubfolderTreeService.CollectSelected(roots);
        selected.ShouldBe(["2026", "2026/2026-01", "2026/2026-02", "Pixel", "Pixel/Camera"], ignoreOrder: true);
    }

    [Fact]
    public void RestoreFromStored_computes_indeterminate_parent_when_children_mixed()
    {
        List<SubfolderTreeNode> roots = SubfolderTreeService.BuildTree(
        [
            "2026/2026-01/IMG_1.jpg",
            "2026/2026-02/IMG_2.jpg",
        ]);

        roots[0].RestoreFromStored(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2026/2026-01" });

        roots[0].IsChecked.ShouldBeNull();
        roots[0].Children[0].IsChecked.ShouldBe(true);
        roots[0].Children[1].IsChecked.ShouldBe(false);
    }

    [Fact]
    public void DebouncedCoordinator_coalesces_writes_and_restores_empty_selection_via_sentinel()
    {
        SeedArchive("2026/2026-01/IMG_1.jpg", "2026/2026-02/IMG_2.jpg");

        var clock = new FakeTimeProvider();
        HashSet<string> currentSelection = ["2026/2026-01"];

        using var coordinator = new DebouncedScopeSelectionCoordinator(
            () => "google_upload",
            () => "default",
            () => currentSelection,
            clock,
            ImmediateUiDispatcher.Instance);

        List<SubfolderTreeNode> loaded = coordinator.ReloadForArchive(tempDir);
        loaded.Count.ShouldBe(1);
        loaded[0].IsChecked.ShouldBe(true);

        // Schedule save; before 300ms nothing should be written yet.
        coordinator.ScheduleSave();
        clock.Advance(TimeSpan.FromMilliseconds(299));
        using (var j = TransferJournal.OpenReadOnly(tempDir))
        {
            j.GetScopeSubfolderSelections("google_upload", "default").ShouldBeEmpty();
        }

        // At 300ms the debounced write lands in the journal.
        clock.Advance(TimeSpan.FromMilliseconds(1));
        List<SubfolderTreeNode> restored = SubfolderTreeService.LoadAndRestore(tempDir, "google_upload", "default");
        restored[0].IsChecked.ShouldBeNull();
        restored[0].Children[0].IsChecked.ShouldBe(true);
        restored[0].Children[1].IsChecked.ShouldBe(false);

        // Empty selection persists NoneSentinel so reload keeps everything unchecked (not all-checked default).
        currentSelection = [];
        coordinator.Flush();
        List<SubfolderTreeNode> restoredEmpty = SubfolderTreeService.LoadAndRestore(tempDir, "google_upload", "default");
        restoredEmpty[0].IsChecked.ShouldBe(false);
    }

    private void SeedArchive(params string[] destPaths)
    {
        using var journal = TransferJournal.Open(tempDir);
        foreach (string dest in destPaths)
        {
            var rf = new RemoteFile("/DCIM/" + Path.GetFileName(dest), 1024, null);
            journal.EnsurePending(rf);
            journal.MarkDone(rf.Path, rf.Size, dest, MediaMetadata.Empty, DateTimeOffset.UtcNow);
        }
    }
}
