using NSubstitute;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.GooglePhotos;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.GooglePhotos;

public sealed class GooglePhotosSessionServiceTests
{
    private static readonly IReadOnlyDictionary<string, string> EmptyKeys = new Dictionary<string, string>();
    private readonly IGooglePhotosEngine engine = Substitute.For<IGooglePhotosEngine>();
    private readonly IUpdateWorkGate updateGate = Substitute.For<IUpdateWorkGate>();
    private readonly HashSet<string> existingFiles = new(StringComparer.OrdinalIgnoreCase);

    private GooglePhotosSessionService CreateService() =>
        new(engine, updateGate, FallbackStringLocalizer.Instance, path => existingFiles.Contains(path));

    [Fact]
    public async Task TestProxy_auto_normalizes_bare_port_only_on_success()
    {
        engine.TestProxyAsync("7890", Arg.Any<CancellationToken>())
            .Returns(new GooglePhotosProxyTestResult(true, 45, "OK", "http://127.0.0.1:7890"));
        engine.TestProxyAsync("http://127.0.0.1:7890", Arg.Any<CancellationToken>())
            .Returns(new GooglePhotosProxyTestResult(true, 40, "OK", "http://127.0.0.1:7890"));

        using var service = CreateService();

        var portOutcome = await service.TestProxyAsync("7890", TestContext.Current.CancellationToken);
        portOutcome.Success.ShouldBeTrue();
        portOutcome.NormalizedProxyToAdopt.ShouldBe("http://127.0.0.1:7890");

        var urlOutcome = await service.TestProxyAsync("http://127.0.0.1:7890", TestContext.Current.CancellationToken);
        urlOutcome.NormalizedProxyToAdopt.ShouldBeNull();
    }

    [Fact]
    public async Task StartSync_blocks_when_update_installing_and_handles_empty_plan()
    {
        using var service = CreateService();
        var sink = new RecordingSink();

        updateGate.IsInstalling.Returns(true);
        var blocked = await service.StartSyncAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        blocked.Kind.ShouldBe(GooglePhotosSessionOutcomeKind.BlockedByUpdateGate);

        updateGate.IsInstalling.Returns(false);
        engine.PrepareUpload("/archive", Arg.Any<GooglePhotosSyncConfig>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<GooglePhotosPreparationProgress>?>())
            .Returns(new GooglePhotosUploadPlan([], null));

        var empty = await service.StartSyncAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        empty.Kind.ShouldBe(GooglePhotosSessionOutcomeKind.NoCandidates);
    }

    [Fact]
    public async Task StartSync_pause_and_resume_preserves_progress_and_uploads_only_remaining_files()
    {
        string f1 = Path.GetFullPath("/archive/2026-01/IMG_1.jpg");
        string f2 = Path.GetFullPath("/archive/2026-01/IMG_2.jpg");
        existingFiles.Add(f1);
        existingFiles.Add(f2);

        var plan = new GooglePhotosUploadPlan(
        [
            new GooglePhotosPreparedFile(f1, 1000, 0, null),
            new GooglePhotosPreparedFile(f2, 2000, 0, null),
        ], null);

        engine.PrepareUpload("/archive", Arg.Any<GooglePhotosSyncConfig>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<GooglePhotosPreparationProgress>?>())
            .Returns(plan);

        using var service = CreateService();
        var sink = new RecordingSink();

        // First run uploads f1, then pauses.
        engine.SyncAsync(
                "/archive",
                Arg.Any<GooglePhotosSyncConfig>(),
                Arg.Any<IProgress<GooglePhotosProgressSnapshot>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<GooglePhotosProgressEvent>?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<GooglePhotosUploadPlan?>())
            .Returns(callInfo =>
            {
                var progress = callInfo.ArgAt<IProgress<GooglePhotosProgressSnapshot>?>(2);
                var onItem = callInfo.ArgAt<Action<GooglePhotosProgressEvent>?>(4);
                var ct = callInfo.ArgAt<CancellationToken>(5);

                onItem?.Invoke(new GooglePhotosProgressEvent
                {
                    Phase = "completed",
                    Filename = "IMG_1.jpg",
                    Path = f1,
                    BytesCompleted = 1000,
                    BytesTotal = 1000,
                });
                progress?.Report(new GooglePhotosProgressSnapshot(
                    TotalFiles: 2,
                    UploadedFiles: 1,
                    SkippedFiles: 0,
                    FailedFiles: 0,
                    TotalBytes: 3000,
                    UploadedBytes: 1000,
                    OverallPercent: 33.3,
                    SpeedBytesPerSecond: 100_000,
                    CurrentFile: "IMG_1.jpg",
                    CurrentPhase: "uploading",
                    CurrentFilePercent: 100));

                service.RequestPause();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new GooglePhotosSyncResult(1, 0, 0, 1000, EmptyKeys));
            });

        var paused = await service.StartSyncAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        paused.Kind.ShouldBe(GooglePhotosSessionOutcomeKind.Paused);
        service.IsPaused.ShouldBeTrue();
        service.UploadedCount.ShouldBe(1);
        service.GetRemainingFilesForResume().ShouldBe([f2]);

        // Second call (Resume): verify ExplicitTargetFiles == [f2] and base counts carried over.
        GooglePhotosSyncConfig? capturedResumeConfig = null;
        engine.SyncAsync(
                "/archive",
                Arg.Any<GooglePhotosSyncConfig>(),
                Arg.Any<IProgress<GooglePhotosProgressSnapshot>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<GooglePhotosProgressEvent>?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<GooglePhotosUploadPlan?>())
            .Returns(callInfo =>
            {
                capturedResumeConfig = callInfo.ArgAt<GooglePhotosSyncConfig>(1);
                var onItem = callInfo.ArgAt<Action<GooglePhotosProgressEvent>?>(4);
                onItem?.Invoke(new GooglePhotosProgressEvent
                {
                    Phase = "completed",
                    Filename = "IMG_2.jpg",
                    Path = f2,
                    BytesCompleted = 2000,
                    BytesTotal = 2000,
                });
                return Task.FromResult(new GooglePhotosSyncResult(2, 0, 0, 3000, EmptyKeys));
            });

        var resumed = await service.ResumeSyncAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        resumed.Kind.ShouldBe(GooglePhotosSessionOutcomeKind.Completed);
        resumed.UploadedCount.ShouldBe(2);
        service.IsPaused.ShouldBeFalse();
        capturedResumeConfig.ShouldNotBeNull();
        capturedResumeConfig!.ExplicitTargetFiles.ShouldBe([f2]);
        capturedResumeConfig.BaseUploadedFiles.ShouldBe(1);
        capturedResumeConfig.SessionTotalFiles.ShouldBe(2);
        capturedResumeConfig.SessionTotalBytes.ShouldBe(3000);
    }

    [Fact]
    public async Task RetryFailed_clears_recovered_failure_and_restores_paused_state()
    {
        string f1 = Path.GetFullPath("/archive/2026-01/IMG_FAIL.jpg");
        string f2 = Path.GetFullPath("/archive/2026-01/IMG_PENDING.jpg");
        existingFiles.Add(f1);
        existingFiles.Add(f2);

        var plan = new GooglePhotosUploadPlan(
        [
            new GooglePhotosPreparedFile(f1, 1000, 0, null),
            new GooglePhotosPreparedFile(f2, 2000, 0, null),
        ], null);

        engine.PrepareUpload("/archive", Arg.Any<GooglePhotosSyncConfig>(), Arg.Any<CancellationToken>(), Arg.Any<IProgress<GooglePhotosPreparationProgress>?>())
            .Returns(plan);

        using var service = CreateService();
        var sink = new RecordingSink();

        // Fail f1, then pause.
        engine.SyncAsync(
                "/archive",
                Arg.Any<GooglePhotosSyncConfig>(),
                Arg.Any<IProgress<GooglePhotosProgressSnapshot>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<GooglePhotosProgressEvent>?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<GooglePhotosUploadPlan?>())
            .Returns(callInfo =>
            {
                var onItem = callInfo.ArgAt<Action<GooglePhotosProgressEvent>?>(4);
                var ct = callInfo.ArgAt<CancellationToken>(5);
                onItem?.Invoke(new GooglePhotosProgressEvent
                {
                    Phase = "error",
                    Filename = "IMG_FAIL.jpg",
                    Path = f1,
                    BytesTotal = 1000,
                    Error = "network reset",
                });
                service.RequestPause();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new GooglePhotosSyncResult(0, 0, 1, 0, EmptyKeys));
            });

        await service.StartSyncAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        service.IsPaused.ShouldBeTrue();
        service.GetFailedRecords().Count.ShouldBe(1);

        // Retry succeeds for f1; paused state should be restored because f2 is still pending.
        engine.SyncAsync(
                "/archive",
                Arg.Any<GooglePhotosSyncConfig>(),
                Arg.Any<IProgress<GooglePhotosProgressSnapshot>?>(),
                Arg.Any<Action<string>?>(),
                Arg.Any<Action<GooglePhotosProgressEvent>?>(),
                Arg.Any<CancellationToken>(),
                Arg.Any<GooglePhotosUploadPlan?>())
            .Returns(callInfo =>
            {
                var config = callInfo.ArgAt<GooglePhotosSyncConfig>(1);
                config.SkipExistingFilenames.ShouldBeFalse();
                config.ExplicitTargetFiles.ShouldBe([f1]);
                var onItem = callInfo.ArgAt<Action<GooglePhotosProgressEvent>?>(4);
                onItem?.Invoke(new GooglePhotosProgressEvent
                {
                    Phase = "completed",
                    Filename = "IMG_FAIL.jpg",
                    Path = f1,
                    BytesCompleted = 1000,
                    BytesTotal = 1000,
                });
                return Task.FromResult(new GooglePhotosSyncResult(1, 0, 0, 1000, EmptyKeys));
            });

        var retryOutcome = await service.RetryFailedAsync("/archive", new GooglePhotosSyncConfig(), sink, TestContext.Current.CancellationToken);
        retryOutcome.Kind.ShouldBe(GooglePhotosSessionOutcomeKind.Completed);
        service.GetFailedRecords().ShouldBeEmpty();
        service.GetUploadedRecords().Count.ShouldBe(1);
        service.UploadedCount.ShouldBe(1);
        service.FailedCount.ShouldBe(0);
        service.IsPaused.ShouldBeTrue();
    }

    [Fact]
    public void BuildProgressView_handles_upload_eta_and_finalization_stages()
    {
        var uploadView = GooglePhotosSessionService.BuildProgressView(
            new GooglePhotosProgressSnapshot(
                TotalFiles: 10,
                UploadedFiles: 4,
                SkippedFiles: 1,
                FailedFiles: 0,
                TotalBytes: 10_000_000,
                UploadedBytes: 5_000_000,
                OverallPercent: 50,
                SpeedBytesPerSecond: 1_000_000,
                CurrentFile: "IMG_5.jpg",
                CurrentPhase: "uploading",
                CurrentFilePercent: 50),
            isRetry: false,
            isPauseRequested: false,
            FallbackStringLocalizer.Instance);

        uploadView.IsFinalizing.ShouldBeFalse();
        uploadView.RemainingCount.ShouldBe(5);
        uploadView.Eta.ShouldBe(TimeSpan.FromSeconds(5));
        uploadView.ProgressKey.ShouldBe("FmtGoogleProgress");

        var finalizingView = GooglePhotosSessionService.BuildProgressView(
            new GooglePhotosProgressSnapshot(10, 10, 0, 0, 100, 100, 100, 0, "", "", 0)
            {
                Stage = "archiving",
                StageProcessed = 3,
                StageTotal = 6,
            },
            isRetry: false,
            isPauseRequested: false,
            FallbackStringLocalizer.Instance);

        finalizingView.IsFinalizing.ShouldBeTrue();
        finalizingView.IsIndeterminate.ShouldBeFalse();
        finalizingView.ProgressPercent.ShouldBe(50);
        finalizingView.ProgressKey.ShouldBe("FmtGoogleFinalizationProgress");

        var indeterminateView = GooglePhotosSessionService.BuildProgressView(
            new GooglePhotosProgressSnapshot(10, 10, 0, 0, 100, 100, 100, 0, "", "", 0)
            {
                Stage = "finishing",
                StageProcessed = 0,
                StageTotal = 0,
            },
            isRetry: false,
            isPauseRequested: false,
            FallbackStringLocalizer.Instance);

        indeterminateView.IsFinalizing.ShouldBeTrue();
        indeterminateView.IsIndeterminate.ShouldBeTrue();
        indeterminateView.ProgressKey.ShouldBe("FmtGoogleFinalizationPending");
    }

    private sealed class RecordingSink : IGooglePhotosSyncSink
    {
        public List<string> Logs { get; } = [];
        public List<GooglePhotosSyncItemRecord> Items { get; } = [];

        public void OnLog(string message) => Logs.Add(message);
        public void OnPreparationProgress(GooglePhotosPreparationProgress progress) { }
        public void OnProgress(GooglePhotosProgressView progress) { }
        public void OnItemProcessed(GooglePhotosSyncItemRecord record, bool removedFromFailed, bool updatedExistingFailed, bool isRetry) =>
            Items.Add(record);
    }
}
