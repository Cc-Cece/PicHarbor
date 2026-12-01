using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Android;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Transfer;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Tasks;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class Round4SyncAndBrowserLoginTests
{
    [Fact]
    public async Task GoogleBrowserLogin_InServerMode_IsDisabledAndReturns403()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureOptions: opts => opts.BindMode = ServerOptions.ModeServer,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserEnvironment>(new FakeBrowserEnv(available: true)));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using JsonDocument statusDoc = JsonDocument.Parse(await (await client.GetAsync("/api/google-photos/auth/status", ct)).Content.ReadAsStringAsync(ct));
        statusDoc.RootElement.GetProperty("browserLoginAvailable").GetBoolean().ShouldBeFalse();

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/google-photos/auth/browser-login", new { }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using JsonDocument errDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct));
        errDoc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("BROWSER_LOGIN_DISABLED");
    }

    [Fact]
    public async Task GoogleBrowserLogin_FromNonLoopbackOrigin_Returns403BrowserLoginDisabled()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ISetupOriginChecker>(new StubOriginChecker(isLoopback: false)));
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserEnvironment>(new FakeBrowserEnv(available: true)));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using JsonDocument statusDoc = JsonDocument.Parse(await (await client.GetAsync("/api/google-photos/auth/status", ct)).Content.ReadAsStringAsync(ct));
        statusDoc.RootElement.GetProperty("browserLoginAvailable").GetBoolean().ShouldBeFalse();

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/google-photos/auth/browser-login", new { }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using JsonDocument errDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct));
        errDoc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("BROWSER_LOGIN_DISABLED");
    }

    [Fact]
    public async Task GoogleBrowserLogin_WhenNoBrowserOrHeadless_Returns403BrowserLoginDisabled()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserEnvironment>(new FakeBrowserEnv(available: false)));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        using JsonDocument statusDoc = JsonDocument.Parse(await (await client.GetAsync("/api/google-photos/auth/status", ct)).Content.ReadAsStringAsync(ct));
        statusDoc.RootElement.GetProperty("browserLoginAvailable").GetBoolean().ShouldBeFalse();

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/google-photos/auth/browser-login", new { }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using JsonDocument errDoc = JsonDocument.Parse(await startResp.Content.ReadAsStringAsync(ct));
        errDoc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("BROWSER_LOGIN_DISABLED");
    }

    [Fact]
    public async Task GoogleBrowserLogin_CapturesOAuthToken_ExchangesAuthData_AndCleansTempProfile()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string? capturedProfileDir = null;
        var fakeEnv = new FakeBrowserEnv(available: true);
        var fakeCapturer = new FakeBrowserTokenCapturer(async (tempDir, onReady, token) =>
        {
            capturedProfileDir = tempDir;
            Directory.CreateDirectory(tempDir);
            await File.WriteAllTextAsync(Path.Combine(tempDir, "DevToolsActivePort"), "9222\n/devtools/browser/test", token);
            onReady();
            return "fake-oauth-cookie-token";
        });
        var fakeEngine = new FakeGooglePhotosEngine();

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserEnvironment>(fakeEnv));
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserTokenCapturer>(fakeCapturer));
                services.Replace(ServiceDescriptor.Singleton<IGooglePhotosEngine>(fakeEngine));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage startResp = await client.PostAsJsonAsync("/api/google-photos/auth/browser-login", new { }, ct);
        startResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        string finalState = "";
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(50, ct);
            using JsonDocument doc = JsonDocument.Parse(await (await client.GetAsync("/api/google-photos/auth/browser-login/status", ct)).Content.ReadAsStringAsync(ct));
            finalState = doc.RootElement.GetProperty("state").GetString() ?? "";
            if (finalState is "succeeded" or "failed" or "cancelled")
            {
                break;
            }
        }

        finalState.ShouldBe("succeeded");
        capturedProfileDir.ShouldNotBeNullOrWhiteSpace();
        Directory.Exists(capturedProfileDir!).ShouldBeFalse();

        using JsonDocument authDoc = JsonDocument.Parse(await (await client.GetAsync("/api/google-photos/auth/status", ct)).Content.ReadAsStringAsync(ct));
        authDoc.RootElement.GetProperty("connected").GetBoolean().ShouldBeTrue();
        authDoc.RootElement.GetProperty("email").GetString().ShouldBe("tester@example.com");
    }

    [Fact]
    public async Task GoogleBrowserLogin_Cancel_StopsSessionAndCleansTempProfile()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string? capturedProfileDir = null;
        var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCapturer = new FakeBrowserTokenCapturer(async (tempDir, onReady, token) =>
        {
            capturedProfileDir = tempDir;
            Directory.CreateDirectory(tempDir);
            onReady();
            readyTcs.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return null;
        });

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserEnvironment>(new FakeBrowserEnv(available: true)));
                services.Replace(ServiceDescriptor.Singleton<IGoogleBrowserTokenCapturer>(fakeCapturer));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await client.PostAsJsonAsync("/api/google-photos/auth/browser-login", new { }, ct)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        HttpResponseMessage cancelResp = await client.PostAsync("/api/google-photos/auth/browser-login/cancel", null, ct);
        cancelResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument cancelDoc = JsonDocument.Parse(await cancelResp.Content.ReadAsStringAsync(ct));
        cancelDoc.RootElement.GetProperty("state").GetString().ShouldBe("cancelled");

        for (int i = 0; i < 20 && capturedProfileDir is not null && Directory.Exists(capturedProfileDir); i++)
        {
            await Task.Delay(50, ct);
        }

        capturedProfileDir.ShouldNotBeNullOrWhiteSpace();
        Directory.Exists(capturedProfileDir!).ShouldBeFalse();
    }

    [Fact]
    public async Task IPhoneSyncAndAndroidSync_StartCompleteAndReportItems()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IIPhoneSyncRunner>(new FakeIPhoneSyncRunner()));
                services.Replace(ServiceDescriptor.Singleton<IAndroidSyncRunner>(new FakeAndroidSyncRunner()));
            });

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. iPhone Sync
        HttpResponseMessage iphoneResp = await client.PostAsJsonAsync("/api/tasks/iphone-sync", new
        {
            libraryId = "main",
            deviceModel = "iPhone 15 Pro",
            albumMode = "yearMonth",
            scopeMode = "all"
        }, ct);
        iphoneResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using JsonDocument iphoneDoc = JsonDocument.Parse(await iphoneResp.Content.ReadAsStringAsync(ct));
        string iphoneTaskId = iphoneDoc.RootElement.GetProperty("taskId").GetString()!;
        iphoneDoc.RootElement.GetProperty("kind").GetString().ShouldBe("IPhoneSync");

        JsonElement finalIPhone = await WaitForTerminalTaskAsync(client, iphoneTaskId, ct);
        finalIPhone.GetProperty("state").GetString().ShouldBe("Completed");
        finalIPhone.GetProperty("copiedCount").GetInt32().ShouldBe(1);

        using JsonDocument iphoneItems = JsonDocument.Parse(await (await client.GetAsync($"/api/tasks/{iphoneTaskId}/items?status=copied", ct)).Content.ReadAsStringAsync(ct));
        iphoneItems.RootElement.GetProperty("items").GetArrayLength().ShouldBe(1);

        // 2. Android Sync
        HttpResponseMessage androidResp = await client.PostAsJsonAsync("/api/tasks/android-sync", new
        {
            libraryId = "main",
            host = "192.168.1.50",
            port = 2121,
            restoreMode = "default",
            scopeMode = "all"
        }, ct);
        androidResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using JsonDocument androidDoc = JsonDocument.Parse(await androidResp.Content.ReadAsStringAsync(ct));
        string androidTaskId = androidDoc.RootElement.GetProperty("taskId").GetString()!;
        androidDoc.RootElement.GetProperty("kind").GetString().ShouldBe("AndroidSync");

        JsonElement finalAndroid = await WaitForTerminalTaskAsync(client, androidTaskId, ct);
        finalAndroid.GetProperty("state").GetString().ShouldBe("Completed");
        finalAndroid.GetProperty("copiedCount").GetInt32().ShouldBe(2);

        using JsonDocument androidItems = JsonDocument.Parse(await (await client.GetAsync($"/api/tasks/{androidTaskId}/items", ct)).Content.ReadAsStringAsync(ct));
        androidItems.RootElement.GetProperty("items").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task ToolsAndWirelessEndpoints_WorkEndToEnd()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // DB Metrics
        HttpResponseMessage metricsResp = await client.GetAsync("/api/tools/db-metrics?libraryId=main", ct);
        metricsResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument metricsDoc = JsonDocument.Parse(await metricsResp.Content.ReadAsStringAsync(ct));
        metricsDoc.RootElement.GetProperty("coreFilesCount").GetInt32().ShouldBeGreaterThan(0);

        // Reorganize Preview
        HttpResponseMessage reorgResp = await client.PostAsJsonAsync("/api/tools/reorganize/preview", new
        {
            libraryId = "main",
            scheme = "year"
        }, ct);
        reorgResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument reorgDoc = JsonDocument.Parse(await reorgResp.Content.ReadAsStringAsync(ct));
        reorgDoc.RootElement.GetProperty("scheme").GetString().ShouldBe("year");

        // Maintenance check & recycled list
        HttpResponseMessage checkResp = await client.PostAsJsonAsync("/api/tools/maintenance/check", new { libraryId = "main" }, ct);
        checkResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage recycledResp = await client.GetAsync("/api/tools/maintenance/recycled?libraryId=main", ct);
        recycledResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Wireless start / refresh / stop
        HttpResponseMessage wStart = await client.PostAsync("/api/wireless/start", null, ct);
        wStart.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument wDoc = JsonDocument.Parse(await wStart.Content.ReadAsStringAsync(ct));
        wDoc.RootElement.GetProperty("running").GetBoolean().ShouldBeTrue();
        wDoc.RootElement.GetProperty("code").GetString().ShouldNotBeNullOrWhiteSpace();
        wDoc.RootElement.GetProperty("qrSvgDataUri").GetString()!.ShouldStartWith("data:image/svg+xml;base64,");

        HttpResponseMessage wStop = await client.PostAsync("/api/wireless/stop", null, ct);
        wStop.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument wStopDoc = JsonDocument.Parse(await wStop.Content.ReadAsStringAsync(ct));
        wStopDoc.RootElement.GetProperty("running").GetBoolean().ShouldBeFalse();
    }

    private static async Task<JsonElement> WaitForTerminalTaskAsync(HttpClient client, string taskId, CancellationToken ct)
    {
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(50, ct);
            string json = await (await client.GetAsync($"/api/tasks/{taskId}", ct)).Content.ReadAsStringAsync(ct);
            using JsonDocument doc = JsonDocument.Parse(json);
            string state = doc.RootElement.GetProperty("state").GetString() ?? "";
            if (state is "Completed" or "Failed" or "Cancelled")
            {
                return doc.RootElement.Clone();
            }
        }

        throw new TimeoutException($"Task {taskId} did not finish in time.");
    }

    private sealed class StubOriginChecker(bool isLoopback) : ISetupOriginChecker
    {
        public bool IsLoopback(HttpContext context) => isLoopback;
    }

    private sealed class FakeBrowserEnv(bool available) : IGoogleBrowserEnvironment
    {
        public bool IsNoBrowserEnvSet() => !available;
        public bool HasDesktopDisplay() => available;
        public string? FindChromiumExecutable() => available ? "/usr/bin/fake-chromium" : null;
        public string ResolveTempProfileParentDir() => Path.Combine(Path.GetTempPath(), "picharbor-test-browser-profiles");
    }

    private sealed class FakeBrowserTokenCapturer(
        Func<string, Action, CancellationToken, Task<string?>> handler) : IGoogleBrowserTokenCapturer
    {
        public Task<string?> CaptureOAuthTokenAsync(
            string browserExecutablePath,
            string? proxy,
            string tempProfileDir,
            Action onWindowReady,
            CancellationToken ct) => handler(tempProfileDir, onWindowReady, ct);
    }

    private sealed class FakeGooglePhotosEngine : IGooglePhotosEngine
    {
        public Task<GooglePhotosAuthTestResult> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosAuthTestResult(true, "tester@example.com", null, "Token=master_abc&Email=tester@example.com"));

        public Task<GooglePhotosProxyTestResult> TestProxyAsync(string? proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosProxyTestResult(true, 12, "OK", proxy));

        public GooglePhotosUploadPlan PrepareUpload(
            string? archivePath,
            GooglePhotosSyncConfig config,
            CancellationToken cancellationToken = default,
            IProgress<GooglePhotosPreparationProgress>? preparationProgress = null) =>
            throw new NotSupportedException();

        public Task<GooglePhotosSyncResult> SyncAsync(
            string archivePath,
            GooglePhotosSyncConfig config,
            IProgress<GooglePhotosProgressSnapshot>? progress,
            Action<string>? onLog,
            Action<GooglePhotosProgressEvent>? onItemProcessed,
            CancellationToken cancellationToken = default,
            GooglePhotosUploadPlan? preparedPlan = null) =>
            Task.FromResult(new GooglePhotosSyncResult(0, 0, 0, 0, new Dictionary<string, string>()));
    }

    private sealed class FakeIPhoneSyncRunner : IIPhoneSyncRunner
    {
        public Task<IPhoneSyncResult> ExportAsync(
            string archiveRoot,
            IPhoneExportConfig config,
            TransferPauseGate pauseGate,
            IProgress<ProgressSnapshot> progress,
            Action<TaskTransferItem>? onItem,
            CancellationToken ct)
        {
            onItem?.Invoke(new TaskTransferItem("copied", "2024-08/A.JPG", "2024-08/A.JPG", "A.JPG", 1024, "1.0 KB", null));
            return Task.FromResult(new IPhoneSyncResult(1, 1, 0, 0, 0, 1024, TimeSpan.FromMilliseconds(10)));
        }
    }

    private sealed class FakeAndroidSyncRunner : IAndroidSyncRunner
    {
        public Task<AndroidSyncResult> SyncAsync(
            string archiveRoot,
            AndroidSyncConfig config,
            bool confirmIdentityMismatch,
            TransferPauseGate pauseGate,
            IProgress<ProgressSnapshot> progress,
            Action<TaskTransferItem>? onItem,
            CancellationToken ct)
        {
            onItem?.Invoke(new TaskTransferItem("copied", "2024-08/A.JPG", "/DCIM/PicHarbor/2024-08/A.JPG", "A.JPG", 1024, "1.0 KB", null));
            onItem?.Invoke(new TaskTransferItem("copied", "2024-09/B.MOV", "/DCIM/PicHarbor/2024-09/B.MOV", "B.MOV", 2048, "2.0 KB", null));
            return Task.FromResult(new AndroidSyncResult("android-test-1", 2, 0, 0, 3072));
        }
    }
}
