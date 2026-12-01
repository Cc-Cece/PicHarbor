using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Errors;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using PicHarbor.Server.Tasks;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class BackupTaskEndpointsTests
{
    [Fact]
    public async Task AndroidBackup_Lifecycle_AuthAndTraversalGuards()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeFactory = new FakeAndroidFtpSessionFactory(
            files: [new RemoteFile("/DCIM/Camera/IMG_001.jpg", ServerTestHost.SamplePhotoBytes.Length, DateTimeOffset.UtcNow)],
            fileBytes: ServerTestHost.SamplePhotoBytes);

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IAndroidFtpSessionFactory>(fakeFactory)));
        using HttpClient client = host.CreateClient(out _);

        // Unauthenticated start -> 401
        HttpResponseMessage unauth = await client.PostAsJsonAsync("/api/tasks/android-backup", new
        {
            libraryId = "main",
            host = "127.0.0.1",
            port = 2121,
            selectedAlbumPaths = new[] { "/DCIM/Camera" }
        }, ct);
        unauth.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Traversal in deviceSubdir -> 400 PATH_TRAVERSAL_REJECTED
        HttpResponseMessage badSubdir = await client.PostAsJsonAsync("/api/tasks/android-backup", new
        {
            libraryId = "main",
            host = "127.0.0.1",
            port = 2121,
            deviceSubdir = "../escape",
            selectedAlbumPaths = new[] { "/DCIM/Camera" }
        }, ct);
        badSubdir.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (JsonDocument doc = JsonDocument.Parse(await badSubdir.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PATH_TRAVERSAL_REJECTED");
        }

        // Start valid backup -> 202 Accepted
        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/tasks/android-backup", new
        {
            libraryId = "main",
            host = "127.0.0.1",
            port = 2121,
            deviceModel = "Pixel 9",
            selectedAlbumPaths = new[] { "/DCIM/Camera" }
        }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId;
        using (JsonDocument doc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct)))
        {
            taskId = doc.RootElement.GetProperty("taskId").GetString()!;
        }

        // Poll until terminal state
        JsonElement finalTask = await WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("state").GetString().ShouldBe("Completed");
        finalTask.GetProperty("copiedCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AndroidBackup_PauseResumeConflictAndCancel()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var startedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fakeFactory = new FakeAndroidFtpSessionFactory(
            files:
            [
                new RemoteFile("/DCIM/Camera/IMG_001.jpg", ServerTestHost.SamplePhotoBytes.Length, DateTimeOffset.UtcNow),
                new RemoteFile("/DCIM/Camera/IMG_002.jpg", ServerTestHost.SamplePhotoBytes.Length, DateTimeOffset.UtcNow)
            ],
            fileBytes: ServerTestHost.SamplePhotoBytes,
            onDownloadStart: () =>
            {
                startedGate.TrySetResult();
                return releaseGate.Task;
            });

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IAndroidFtpSessionFactory>(fakeFactory)));
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage start1 = await client.PostAsJsonAsync("/api/tasks/android-backup", new
        {
            libraryId = "main",
            host = "127.0.0.1",
            port = 2121,
            selectedAlbumPaths = new[] { "/DCIM/Camera" }
        }, ct);
        start1.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId = JsonDocument.Parse(await start1.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;

        await startedGate.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Second start of same kind -> 409 TASK_ALREADY_RUNNING
        HttpResponseMessage start2 = await client.PostAsJsonAsync("/api/tasks/android-backup", new
        {
            libraryId = "main",
            host = "127.0.0.1",
            port = 2121,
            selectedAlbumPaths = new[] { "/DCIM/Camera" }
        }, ct);
        start2.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (JsonDocument doc = JsonDocument.Parse(await start2.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("TASK_ALREADY_RUNNING");
        }

        // Pause -> Paused, Resume -> Running
        HttpResponseMessage pauseResp = await client.PostAsync($"/api/tasks/{taskId}/pause", null, ct);
        pauseResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonDocument.Parse(await pauseResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("state").GetString().ShouldBe("Paused");

        HttpResponseMessage resumeResp = await client.PostAsync($"/api/tasks/{taskId}/resume", null, ct);
        resumeResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonDocument.Parse(await resumeResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("state").GetString().ShouldBe("Running");

        // Cancel -> Cancelled
        HttpResponseMessage cancelResp = await client.PostAsync($"/api/tasks/{taskId}/cancel", null, ct);
        cancelResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        releaseGate.TrySetResult();

        JsonElement finalTask = await WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("state").GetString().ShouldBe("Cancelled");
    }

    [Fact]
    public async Task GooglePhotosSync_RunsWithFakeEngineAndCompletes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeEngine = new FakeGooglePhotosEngine();

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IGooglePhotosEngine>(fakeEngine)));
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/tasks/google-photos-sync", new
        {
            libraryId = "main",
            threads = 2
        }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;

        JsonElement finalTask = await WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("state").GetString().ShouldBe("Completed");
        finalTask.GetProperty("copiedCount").GetInt32().ShouldBe(2);
        finalTask.GetProperty("skippedCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task IPhoneBackup_Lifecycle_AuthTraversalConflictPauseResumeAndCancel()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var startedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeRunner = new FakeIPhoneBackupRunner(async (_, pauseGate, progress, token) =>
        {
            var tp = new TransferProgress(2, 200);
            progress.Report(tp.Snapshot());
            startedGate.TrySetResult();
            await releaseGate.Task.WaitAsync(token);
            await pauseGate.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return new IPhoneBackupExecutionResult(2, 0, 0, WasCancelled: false);
        });

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IIPhoneBackupRunner>(fakeRunner)));
        using HttpClient client = host.CreateClient(out _);

        // Unauthenticated -> 401
        HttpResponseMessage unauth = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new { libraryId = "main" }, ct);
        unauth.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Traversal -> 400 PATH_TRAVERSAL_REJECTED
        HttpResponseMessage badSubdir = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new
        {
            libraryId = "main",
            deviceSubdir = "../escape"
        }, ct);
        badSubdir.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (JsonDocument doc = JsonDocument.Parse(await badSubdir.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PATH_TRAVERSAL_REJECTED");
        }

        // Start -> 202
        HttpResponseMessage start1 = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new
        {
            libraryId = "main",
            deviceSubdir = "iPhone16"
        }, ct);
        start1.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId = JsonDocument.Parse(await start1.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;

        await startedGate.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        // Concurrent iPhone backup -> 409 TASK_ALREADY_RUNNING
        HttpResponseMessage start2 = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new { libraryId = "main" }, ct);
        start2.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (JsonDocument doc = JsonDocument.Parse(await start2.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("TASK_ALREADY_RUNNING");
        }

        // Pause -> Resume -> Cancel
        (await client.PostAsync($"/api/tasks/{taskId}/pause", null, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync($"/api/tasks/{taskId}/resume", null, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync($"/api/tasks/{taskId}/cancel", null, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        releaseGate.TrySetResult();

        JsonElement finalTask = await WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("kind").GetString().ShouldBe("IPhoneBackup");
        finalTask.GetProperty("state").GetString().ShouldBe("Cancelled");
    }

    [Fact]
    public async Task IPhoneBackup_MapsPreflightExceptionToStableDriverErrorCode()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeRunner = new FakeIPhoneBackupRunner((_, _, _, _) =>
            throw new PreflightException("usbmuxd socket not reachable at '/var/run/usbmuxd'."));

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<IIPhoneBackupRunner>(fakeRunner)));
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new { libraryId = "main" }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string taskId = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;

        JsonElement finalTask = await WaitForTerminalStateAsync(client, taskId, ct);
        finalTask.GetProperty("state").GetString().ShouldBe("Failed");
        finalTask.GetProperty("errorCode").GetString().ShouldBe("IPHONE_DRIVER_UNAVAILABLE");
    }

    internal static async Task<JsonElement> WaitForTerminalStateAsync(HttpClient client, string taskId, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            HttpResponseMessage resp = await client.GetAsync($"/api/tasks/{taskId}", ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            string state = doc.RootElement.GetProperty("state").GetString()!;
            if (state is "Completed" or "Cancelled" or "Failed")
            {
                return doc.RootElement.Clone();
            }

            await Task.Delay(30, ct);
        }

        throw new TimeoutException($"Task '{taskId}' did not reach a terminal state within timeout.");
    }

    internal sealed class FakeAndroidFtpSessionFactory(
        IReadOnlyList<RemoteFile> files,
        byte[] fileBytes,
        Func<Task>? onDownloadStart = null) : IAndroidFtpSessionFactory
    {
        public IAndroidFtpSession CreateSession() => throw new NotSupportedException();

        public IAndroidBackupClient CreateBackupClient(AndroidFtpEndpoint endpoint, string deviceId, string deviceModel) =>
            new FakeAndroidBackupClient(files, fileBytes, onDownloadStart);
    }

    private sealed class FakeAndroidBackupClient(
        IReadOnlyList<RemoteFile> files,
        byte[] fileBytes,
        Func<Task>? onDownloadStart) : IAndroidBackupClient
    {
        public DeviceInfo? Device { get; } = new("android-test-1", "Pixel 9", "Android");

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> ListDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<RemoteFileInfo> GetFileInfoAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileInfo(fileBytes.Length, DateTimeOffset.UtcNow, IsDirectory: false));

        public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (onDownloadStart is not null)
            {
                await onDownloadStart().WaitAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new MemoryStream(fileBytes, writable: false);
        }

        public Task<IReadOnlyList<RemoteFile>> EnumerateFilesAsync(
            IEnumerable<string> albumPaths,
            AndroidBackupFilterOptions filterOptions,
            DateTime? dateFrom = null,
            DateTime? dateTo = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(files);

        public Task KeepAliveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Dispose() { }
    }

    internal sealed class FakeIPhoneBackupRunner(
        Func<IPhoneBackupExecutionRequest, TransferPauseGate, IProgress<ProgressSnapshot>, CancellationToken, Task<IPhoneBackupExecutionResult>> handler)
        : IIPhoneBackupRunner
    {
        public Task<IPhoneBackupExecutionResult> RunAsync(
            IPhoneBackupExecutionRequest request,
            TransferPauseGate pauseGate,
            IProgress<ProgressSnapshot> progress,
            CancellationToken cancellationToken) =>
            handler(request, pauseGate, progress, cancellationToken);
    }

    internal sealed class FakeGooglePhotosEngine(Func<CancellationToken, Task>? delay = null) : IGooglePhotosEngine
    {
        public Task<GooglePhotosProxyTestResult> TestProxyAsync(string? proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosProxyTestResult(true, 10, "ok", null));

        public Task<GooglePhotosAuthTestResult> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosAuthTestResult(true, "user@example.test", null));

        public GooglePhotosUploadPlan PrepareUpload(
            string? archivePath,
            GooglePhotosSyncConfig config,
            CancellationToken cancellationToken = default,
            IProgress<GooglePhotosPreparationProgress>? preparationProgress = null) =>
            throw new NotSupportedException();

        public async Task<GooglePhotosSyncResult> SyncAsync(
            string archivePath,
            GooglePhotosSyncConfig config,
            IProgress<GooglePhotosProgressSnapshot>? progress,
            Action<string>? onLog,
            Action<GooglePhotosProgressEvent>? onItemProcessed,
            CancellationToken cancellationToken = default,
            GooglePhotosUploadPlan? preparedPlan = null)
        {
            progress?.Report(new GooglePhotosProgressSnapshot(
                TotalFiles: 3,
                UploadedFiles: 1,
                SkippedFiles: 0,
                FailedFiles: 0,
                TotalBytes: 300,
                UploadedBytes: 100,
                OverallPercent: 33.3,
                SpeedBytesPerSecond: 1000,
                CurrentFile: "2024-08/A.JPG",
                CurrentPhase: "uploading",
                CurrentFilePercent: 100));

            if (delay is not null)
            {
                await delay(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();

            return new GooglePhotosSyncResult(
                UploadedCount: 2,
                SkippedCount: 1,
                FailedCount: 0,
                BytesUploaded: 200,
                UploadedMediaKeys: new Dictionary<string, string>());
        }
    }
}
