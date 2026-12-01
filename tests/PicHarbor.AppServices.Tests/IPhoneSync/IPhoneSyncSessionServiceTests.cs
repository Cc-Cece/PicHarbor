using Microsoft.Data.Sqlite;
using NSubstitute;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.IPhoneSync;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.IPhoneSync;

public sealed class IPhoneSyncSessionServiceTests : IDisposable
{
    private readonly string tempDir;
    private readonly IIPhoneSyncEngine engine = Substitute.For<IIPhoneSyncEngine>();
    private readonly IUpdateWorkGate updateGate = Substitute.For<IUpdateWorkGate>();

    public IPhoneSyncSessionServiceTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-iphone-session-" + Guid.NewGuid().ToString("N"));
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
    public async Task RunExport_blocks_when_update_installing_or_archive_missing()
    {
        using var service = new IPhoneSyncSessionService(engine, updateGate);
        var sink = new RecordingSink();
        var pauseGate = new TransferPauseGate();

        updateGate.IsInstalling.Returns(true);
        IPhoneExportOutcome blocked = await service.RunExportAsync(tempDir, "UDID-1", new IPhoneExportConfig(), pauseGate, sink, TestContext.Current.CancellationToken);
        blocked.Kind.ShouldBe(IPhoneExportOutcomeKind.BlockedByUpdateGate);

        updateGate.IsInstalling.Returns(false);
        IPhoneExportOutcome missing = await service.RunExportAsync(Path.Combine(tempDir, "missing"), "UDID-1", new IPhoneExportConfig(), pauseGate, sink, TestContext.Current.CancellationToken);
        missing.Kind.ShouldBe(IPhoneExportOutcomeKind.ArchiveMissing);
    }

    [Fact]
    public async Task RunExport_runs_pending_merge_clears_marker_and_completes_export()
    {
        using (var journal = TransferJournal.Open(tempDir))
        {
            journal.SetPendingSyncFolderMerge("UDID-1", "/old-sync", "/new-sync");
        }

        engine.MergeSyncFolderAsync("/old-sync", "/new-sync", Arg.Any<IProgress<IPhoneSyncFolderMergeProgress>?>(), null, Arg.Any<CancellationToken>())
            .Returns(new IPhoneSyncFolderMergeResult(CopiedCount: 3, SkippedCount: 1, FailedCount: 0, CopiedBytes: 3000));

        engine.ExportAsync(tempDir, Arg.Any<IPhoneExportConfig>(), Arg.Any<IProgress<ProgressSnapshot>?>(), Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>(), Arg.Any<TransferPauseGate?>())
            .Returns(callInfo =>
            {
                var progress = callInfo.ArgAt<IProgress<ProgressSnapshot>?>(2);
                progress?.Report(new ProgressSnapshot(4, 1, 1, 0, 4000, 2000, 1024 * 1024, 1024 * 1024, TimeSpan.FromSeconds(2), "IMG_1.HEIC", 0, 0));
                return Task.FromResult(new IPhoneSyncResult(TotalArchivedCount: 4, CopiedCount: 2, SkippedCount: 1, DeletedCount: 1, FailedCount: 0, TotalCopiedSizeBytes: 2000, Elapsed: TimeSpan.FromSeconds(1)) { ExportedFolder = "/new-sync" });
            });

        using var service = new IPhoneSyncSessionService(engine, updateGate);
        var sink = new RecordingSink();
        var pauseGate = new TransferPauseGate();

        IPhoneExportOutcome outcome = await service.RunExportAsync(tempDir, "UDID-1", new IPhoneExportConfig(), pauseGate, sink, TestContext.Current.CancellationToken);

        outcome.Kind.ShouldBe(IPhoneExportOutcomeKind.Completed);
        outcome.ExportedFolder.ShouldBe("/new-sync");
        outcome.DeletedCount.ShouldBe(1);
        sink.ProgressUpdates.Count.ShouldBe(1);
        sink.ProgressUpdates[0].RemainingFilesCount.ShouldBe(2);

        using (var journal = TransferJournal.OpenReadOnly(tempDir))
        {
            journal.GetPendingSyncFolderMerge("UDID-1").ShouldBeNull();
        }
    }

    [Fact]
    public async Task RunExport_handles_cancellation_and_resumes_pause_gate()
    {
        engine.ExportAsync(tempDir, Arg.Any<IPhoneExportConfig>(), Arg.Any<IProgress<ProgressSnapshot>?>(), Arg.Any<Action<string>?>(), Arg.Any<CancellationToken>(), Arg.Any<TransferPauseGate?>())
            .Returns<Task<IPhoneSyncResult>>(_ => Task.FromCanceled<IPhoneSyncResult>(new CancellationToken(canceled: true)));

        using var service = new IPhoneSyncSessionService(engine, updateGate);
        var sink = new RecordingSink();
        var pauseGate = new TransferPauseGate();
        pauseGate.Pause();

        IPhoneExportOutcome outcome = await service.RunExportAsync(tempDir, "UDID-1", new IPhoneExportConfig(), pauseGate, sink, TestContext.Current.CancellationToken);

        outcome.Kind.ShouldBe(IPhoneExportOutcomeKind.Cancelled);
        pauseGate.IsPaused.ShouldBeFalse();
    }

    private sealed class RecordingSink : IIPhoneExportSink
    {
        public List<string> Logs { get; } = [];
        public List<IPhoneExportProgressView> ProgressUpdates { get; } = [];

        public void OnLog(string message) => Logs.Add(message);
        public void OnPendingMergeProgress(double percent, string text) { }
        public void OnExportProgress(IPhoneExportProgressView progress) => ProgressUpdates.Add(progress);
    }
}
