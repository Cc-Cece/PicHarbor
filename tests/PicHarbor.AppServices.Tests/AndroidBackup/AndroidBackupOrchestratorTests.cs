using System.Text;
using Microsoft.Data.Sqlite;
using NSubstitute;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.AndroidBackup;

public sealed class AndroidBackupOrchestratorTests : IDisposable
{
    private readonly string tempArchive;
    private readonly IAndroidFtpSessionFactory sessionFactory = Substitute.For<IAndroidFtpSessionFactory>();
    private readonly IAndroidBackupConfigStore configStore = Substitute.For<IAndroidBackupConfigStore>();
    private readonly IArchiveProtectionGuard protectionGuard = Substitute.For<IArchiveProtectionGuard>();
    private readonly IDeletedPhotoDecisionPolicy deletedPhotoPolicy = Substitute.For<IDeletedPhotoDecisionPolicy>();
    private readonly IUpdateWorkGate updateWorkGate = Substitute.For<IUpdateWorkGate>();
    private readonly AndroidFtpEndpoint endpoint = new("192.168.1.99", 2121, "anonymous", "");

    public AndroidBackupOrchestratorTests()
    {
        tempArchive = Path.Combine(Path.GetTempPath(), "picharbor-appservices-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempArchive);

        configStore.LoadVerificationSettings().Returns(new BackupVerificationSettings(false, false, true));
        protectionGuard.EnsureArchiveProtectionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        deletedPhotoPolicy.DecideDeletedPhoto(Arg.Any<RemoteFile>()).Returns(true);
        updateWorkGate.IsInstalling.Returns(false);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempArchive))
        {
            Directory.Delete(tempArchive, recursive: true);
        }
    }

    private AndroidBackupOrchestrator CreateOrchestrator() =>
        new(
            sessionFactory,
            configStore,
            protectionGuard,
            deletedPhotoPolicy,
            updateWorkGate,
            FallbackStringLocalizer.Instance,
            findExistingLibraryRoots: () => []);

    private AndroidBackupRequest CreateRequest(params string[] albums) =>
        new(
            endpoint,
            DeviceId: "PH-TEST01",
            DeviceModel: "Pixel 8",
            DestinationPath: tempArchive,
            DeviceSubdir: "Pixel 8",
            SelectedSchemeToken: "month (YYYY-MM)",
            SelectedAlbumPaths: albums.Length > 0 ? albums : ["/DCIM/Camera"],
            FilterOptions: new AndroidBackupFilterOptions { IgnoreSmallImages = false },
            DateFrom: null,
            DateTo: null);

    [Fact]
    public async Task TestConnection_returns_success_and_failure_results()
    {
        IAndroidFtpSession session = Substitute.For<IAndroidFtpSession>();
        sessionFactory.CreateSession().Returns(session);

        var orchestrator = CreateOrchestrator();
        AndroidConnectionTestResult ok = await orchestrator.TestConnectionAsync(endpoint, TestContext.Current.CancellationToken);
        ok.Succeeded.ShouldBeTrue();

        session.ConnectAsync(endpoint, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new IOException("timeout")));
        AndroidConnectionTestResult fail = await orchestrator.TestConnectionAsync(endpoint, TestContext.Current.CancellationToken);
        fail.Succeeded.ShouldBeFalse();
        fail.ErrorMessage.ShouldBe("timeout");
    }

    [Fact]
    public async Task ScanAlbums_returns_discovered_albums()
    {
        IAndroidFtpSession session = Substitute.For<IAndroidFtpSession>();
        var items = new List<AndroidAlbumItem>
        {
            new("Camera", "/DCIM/Camera", 10, 1024, true, "camera"),
        };
        session.DiscoverAlbumsAsync(Arg.Any<AndroidBackupFilterOptions>(), Arg.Any<CancellationToken>()).Returns(items);
        sessionFactory.CreateSession().Returns(session);

        var orchestrator = CreateOrchestrator();
        AndroidAlbumScanResult scan = await orchestrator.ScanAlbumsAsync(
            endpoint, new AndroidBackupFilterOptions(), TestContext.Current.CancellationToken);

        scan.Succeeded.ShouldBeTrue();
        scan.DiscoveredAlbums.Count.ShouldBe(1);
        scan.DiscoveredAlbums[0].RemotePath.ShouldBe("/DCIM/Camera");
    }

    [Fact]
    public async Task RunBackup_blocks_when_update_installing_or_protection_unavailable()
    {
        var orchestrator = CreateOrchestrator();
        var sink = new RecordingSink();
        var pauseGate = new TransferPauseGate();

        updateWorkGate.IsInstalling.Returns(true);
        AndroidBackupOutcome blockedByUpdate = await orchestrator.RunBackupAsync(
            CreateRequest(), pauseGate, sink, TestContext.Current.CancellationToken);
        blockedByUpdate.Kind.ShouldBe(AndroidBackupOutcomeKind.BlockedByUpdateGate);

        updateWorkGate.IsInstalling.Returns(false);
        protectionGuard.EnsureArchiveProtectionAsync(tempArchive, Arg.Any<CancellationToken>()).Returns(false);
        AndroidBackupOutcome blockedByProtection = await orchestrator.RunBackupAsync(
            CreateRequest(), pauseGate, sink, TestContext.Current.CancellationToken);
        blockedByProtection.Kind.ShouldBe(AndroidBackupOutcomeKind.BlockedByProtection);
    }

    [Fact]
    public async Task RunBackup_copies_files_records_journal_and_skips_on_incremental_second_run()
    {
        var payload1 = Encoding.UTF8.GetBytes("synthetic-jpeg-content-one-0123456789");
        var payload2 = Encoding.UTF8.GetBytes("synthetic-jpeg-content-two-abcdefghij");
        var modified = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

        var fakeFiles = new Dictionary<string, (byte[] Bytes, DateTimeOffset Modified)>(StringComparer.OrdinalIgnoreCase)
        {
            ["/DCIM/Camera/PXL_20260510_001.jpg"] = (payload1, modified),
            ["/DCIM/Camera/PXL_20260510_002.jpg"] = (payload2, modified),
        };

        sessionFactory.CreateBackupClient(endpoint, "PH-TEST01", "Pixel 8")
            .Returns(_ => new InMemoryAndroidBackupClient("android:PH-TEST01", "Pixel 8", fakeFiles));

        var orchestrator = CreateOrchestrator();
        var sink1 = new RecordingSink();
        var pauseGate = new TransferPauseGate();

        // First run: copies both files.
        AndroidBackupOutcome first = await orchestrator.RunBackupAsync(
            CreateRequest("/DCIM/Camera"), pauseGate, sink1, TestContext.Current.CancellationToken);

        first.Kind.ShouldBe(AndroidBackupOutcomeKind.Completed);
        first.CopiedCount.ShouldBe(2);
        first.SkippedCount.ShouldBe(0);
        first.FailedCount.ShouldBe(0);
        first.BytesCopied.ShouldBe(payload1.Length + payload2.Length);
        sink1.CompletedRecords.Count.ShouldBe(2);
        sink1.CompletedRecords.ShouldAllBe(r => r.Status == CopyStatus.Copied);

        // Verify journal recorded device, session, and history items.
        using (var journal = TransferJournal.OpenReadOnly(tempArchive))
        {
            journal.ReadManifest().Count.ShouldBe(2);
        }

        // Second run: skips both files as incremental duplicates.
        var sink2 = new RecordingSink();
        AndroidBackupOutcome second = await orchestrator.RunBackupAsync(
            CreateRequest("/DCIM/Camera"), pauseGate, sink2, TestContext.Current.CancellationToken);

        second.Kind.ShouldBe(AndroidBackupOutcomeKind.Completed);
        second.CopiedCount.ShouldBe(0);
        second.SkippedCount.ShouldBe(2);
        second.FailedCount.ShouldBe(0);
        sink2.CompletedRecords.ShouldAllBe(r => r.Status == CopyStatus.Skipped);
    }

    [Fact]
    public async Task RunBackup_handles_empty_enumeration_and_cancellation()
    {
        sessionFactory.CreateBackupClient(endpoint, "PH-TEST01", "Pixel 8")
            .Returns(_ => new InMemoryAndroidBackupClient("android:PH-TEST01", "Pixel 8", []));

        var orchestrator = CreateOrchestrator();
        var sink = new RecordingSink();
        var pauseGate = new TransferPauseGate();

        AndroidBackupOutcome empty = await orchestrator.RunBackupAsync(
            CreateRequest("/DCIM/Camera"), pauseGate, sink, TestContext.Current.CancellationToken);
        empty.Kind.ShouldBe(AndroidBackupOutcomeKind.Empty);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        AndroidBackupOutcome cancelled = await orchestrator.RunBackupAsync(
            CreateRequest("/DCIM/Camera"), pauseGate, sink, cts.Token);
        cancelled.Kind.ShouldBe(AndroidBackupOutcomeKind.Cancelled);
        pauseGate.IsPaused.ShouldBeFalse();
    }

    private sealed class RecordingSink : IAndroidBackupSink
    {
        public List<string> Logs { get; } = [];
        public List<AndroidTransferItemRecord> CompletedRecords { get; } = [];
        public int PlannedItems { get; private set; }

        public void OnLog(string message) => Logs.Add(message);

        public void OnPlanned(int itemCount, int fileCount, long totalBytes) => PlannedItems = itemCount;

        public void OnProgress(ProgressSnapshot snapshot) { }

        public void OnFileCompleted(AndroidTransferItemRecord record, int copiedCount, int skippedCount, int failedCount) =>
            CompletedRecords.Add(record);
    }

    private sealed class InMemoryAndroidBackupClient(
        string udid,
        string name,
        Dictionary<string, (byte[] Bytes, DateTimeOffset Modified)> files) : IAndroidBackupClient
    {
        public DeviceInfo? Device { get; private set; }

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Device = new DeviceInfo(udid, name, "Android");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(files.Keys.Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList());

        public Task<RemoteFileInfo> GetFileInfoAsync(string path, CancellationToken cancellationToken = default)
        {
            var entry = files[path];
            return Task.FromResult(new RemoteFileInfo(entry.Bytes.Length, entry.Modified, IsDirectory: false));
        }

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<Stream>(new MemoryStream(files[path].Bytes, writable: false));
        }

        public Task<IReadOnlyList<RemoteFile>> EnumerateFilesAsync(
            IEnumerable<string> albumPaths,
            AndroidBackupFilterOptions filterOptions,
            DateTime? dateFrom = null,
            DateTime? dateTo = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<RemoteFile> result = files
                .Select(kvp => new RemoteFile(kvp.Key, kvp.Value.Bytes.Length, kvp.Value.Modified))
                .ToList();
            return Task.FromResult(result);
        }

        public Task KeepAliveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() { }
    }
}
