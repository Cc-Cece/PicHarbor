using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Ui;

public sealed class WirelessTransferCompletedRegressionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PicHarbor.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("Could not find repository root.");
    }

    [Fact]
    public void MainViewModel_WirelessTransferCompleted_InvokesOnTransferFinishedChain()
    {
        string path = Path.Combine(FindRepoRoot(), "src", "PicHarbor.Gui", "ViewModels", "MainViewModel.cs");
        string source = File.ReadAllText(path);

        source.ShouldContain("Wireless.TransferCompleted = () => RunOnUi(OnTransferFinished);");
        source.ShouldContain("private void OnTransferFinished()");
        source.ShouldContain("CheckLibraryOnChangeAsync();");
    }
}
