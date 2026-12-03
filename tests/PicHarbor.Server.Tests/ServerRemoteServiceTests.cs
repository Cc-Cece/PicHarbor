using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.Core.Remote;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ServerRemoteServiceTests
{
    [Fact]
    public void RemoteRuntime_SupportsCustomDataDirectoryAndHost_IsolatedFromWpfHome()
    {
        var defaultRt = new RemoteRuntime();
        defaultRt.Host.ShouldBe("desktop");
        defaultRt.DataDirectory.ShouldBe(RemoteRuntime.Home);

        string customDir = Path.Combine(Path.GetTempPath(), "picharbor-rt-" + Guid.NewGuid().ToString("N"), "services");
        var serverRt = new RemoteRuntime(customDir, host: "server");
        serverRt.Host.ShouldBe("server");
        serverRt.DataDirectory.ShouldBe(customDir);
        serverRt.DataDirectory.ShouldNotBe(RemoteRuntime.Home);

        var opts = new ServerOptions { DataDir = Path.GetDirectoryName(customDir)! };
        var coreAdapter = new CoreRemoteMoreRuntime(opts);
        coreAdapter.DataDirectory.ShouldBe(Path.Combine(opts.ResolveDataDir(), "services"));
    }

    [Fact]
    public async Task StartupSequence_RunsSyncStartupResolveSnapshots_AndExposesPendingStartupUi()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fake = new RecordingRemoteRuntime(
            startupResponse: new JsonObject
            {
                ["ok"] = true,
                ["ui"] = new JsonObject
                {
                    ["id"] = "welcome-banner",
                    ["revision"] = 1,
                    ["title"] = "Notice",
                    ["message"] = "Hello Server"
                }
            },
            resolveResponse: new JsonObject
            {
                ["ok"] = true,
                ["scope"] = "",
                ["values"] = new JsonObject
                {
                    ["GooglePhotosThreads"] = 2,
                    ["GroupMediaByDevice"] = true
                },
                ["forced"] = new JsonArray("GooglePhotosThreads"),
                ["hints"] = new JsonObject
                {
                    ["GooglePhotosThreads"] = new JsonObject
                    {
                        ["id"] = "receipt-threads-1",
                        ["scope"] = "",
                        ["message"] = "此设置已由应用配置调整。"
                    }
                }
            });

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.RemoveAll<IRemoteMoreRuntime>();
                services.AddSingleton<IRemoteMoreRuntime>(fake);
            });

        // Wait briefly for hosted startup sequence to complete on fake runtime
        await WaitUntilAsync(() => fake.Calls.Any(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "backup.conditions"), ct);

        List<string> actions = fake.Calls.Select(c => c.Action).ToList();
        int idxSync = actions.IndexOf("sync");
        int idxStartup = actions.IndexOf("startup");
        int idxResolve = actions.IndexOf("resolve");
        int idxObserve = actions.IndexOf("observe");

        idxSync.ShouldBeGreaterThanOrEqualTo(0);
        idxStartup.ShouldBeGreaterThan(idxSync);
        idxResolve.ShouldBeGreaterThan(idxStartup);
        idxObserve.ShouldBeGreaterThan(idxResolve);

        // Verify environment.snapshot reports device_class = "server"
        RecordedCall envCall = fake.Calls.First(c =>
            c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "environment.snapshot");
        envCall.Payload!["fields"]!["device_class"]!.GetValue<string>().ShouldBe("server");

        // Verify policy file persisted under <DataDir>/services/native-policy.json
        ServerRemoteService remoteService = host.Services.GetRequiredService<ServerRemoteService>();
        File.Exists(remoteService.PolicyFilePath).ShouldBeTrue();
        remoteService.PolicyFilePath.ShouldEndWith(Path.Combine("services", "native-policy.json"));

        // Verify resolved values applied to ServerSettingsStore
        ServerSettingsStore settingsStore = host.Services.GetRequiredService<ServerSettingsStore>();
        settingsStore.Snapshot().Preferences!.GooglePhotosThreads.ShouldBe(2);
        settingsStore.Snapshot().Preferences!.GroupMediaByDevice.ShouldBeTrue();

        // Verify authenticated startup-ui + ack round-trip
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage uiResp = await client.GetAsync("/api/remote/startup-ui", ct);
        uiResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject uiJson = JsonNode.Parse(await uiResp.Content.ReadAsStringAsync(ct))!.AsObject();
        uiJson["ui"]!["id"]!.GetValue<string>().ShouldBe("welcome-banner");

        HttpResponseMessage ackResp = await client.PostAsync("/api/remote/startup-ui/ack", null, ct);
        ackResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage uiAfterAck = await client.GetAsync("/api/remote/startup-ui", ct);
        JsonObject uiAfterJson = JsonNode.Parse(await uiAfterAck.Content.ReadAsStringAsync(ct))!.AsObject();
        uiAfterJson["ui"].ShouldBeNull();

        // Verify GET /api/remote/policy returns lockedKeys & hints
        HttpResponseMessage policyResp = await client.GetAsync("/api/remote/policy", ct);
        policyResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject policyJson = JsonNode.Parse(await policyResp.Content.ReadAsStringAsync(ct))!.AsObject();
        policyJson["lockedKeys"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldContain("GooglePhotosThreads");
        policyJson["hints"]!["GooglePhotosThreads"]!["id"]!.GetValue<string>().ShouldBe("receipt-threads-1");

        // Verify PUT /api/settings/preferences rejects locked key with 403 POLICY_LOCKED
        HttpResponseMessage lockedResp = await client.PutAsJsonAsync(
            "/api/settings/preferences",
            new { googlePhotosThreads = 5 },
            ct);
        lockedResp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonObject lockedErr = JsonNode.Parse(await lockedResp.Content.ReadAsStringAsync(ct))!.AsObject();
        lockedErr["error"]!["code"]!.GetValue<string>().ShouldBe("POLICY_LOCKED");

        // Verify unlocked key still succeeds
        HttpResponseMessage unlockedResp = await client.PutAsJsonAsync(
            "/api/settings/preferences",
            new { rebackupDeletedPhotos = true },
            ct);
        unlockedResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Verify POST /api/remote/hint clears hint on first touch & sends receipt
        HttpResponseMessage hintResp1 = await client.PostAsJsonAsync(
            "/api/remote/hint",
            new { key = "GooglePhotosThreads" },
            ct);
        hintResp1.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject hintJson1 = JsonNode.Parse(await hintResp1.Content.ReadAsStringAsync(ct))!.AsObject();
        hintJson1["hadHint"]!.GetValue<bool>().ShouldBeTrue();
        hintJson1["locked"]!.GetValue<bool>().ShouldBeTrue();

        RecordedCall hintCall = fake.Calls.First(c => c.Action == "hint");
        hintCall.Payload!["receipt"]!.GetValue<string>().ShouldBe("receipt-threads-1");

        // Second touch reports hadHint = false (already cleared)
        HttpResponseMessage hintResp2 = await client.PostAsJsonAsync(
            "/api/remote/hint",
            new { key = "GooglePhotosThreads" },
            ct);
        JsonObject hintJson2 = JsonNode.Parse(await hintResp2.Content.ReadAsStringAsync(ct))!.AsObject();
        hintJson2["hadHint"]!.GetValue<bool>().ShouldBeFalse();
        hintJson2["locked"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task UninitializedServer_SkipsRemoteStartup()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fake = new RecordingRemoteRuntime();

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureOptions: opts =>
            {
                // No password hash & SetupCompleted not set => uninitialized
                opts.PasswordHash = "";
                opts.Libraries = [];
            },
            configureServices: services =>
            {
                services.RemoveAll<IRemoteMoreRuntime>();
                services.AddSingleton<IRemoteMoreRuntime>(fake);
            });

        await Task.Delay(150, ct);
        fake.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ObserveTaskTerminal_ReportsBackupBatch_TransferBatch_AndErrorOperation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fake = new RecordingRemoteRuntime();

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.RemoveAll<IRemoteMoreRuntime>();
                services.AddSingleton<IRemoteMoreRuntime>(fake);
            });

        ServerRemoteService remoteService = host.Services.GetRequiredService<ServerRemoteService>();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddSeconds(-5);
        DateTimeOffset end = DateTimeOffset.UtcNow;

        remoteService.ObserveTaskTerminal(new ServerTaskStatus(
            TaskId: "task-backup-1",
            Kind: ServerTaskKind.IPhoneBackup,
            State: ServerTaskState.Completed,
            LibraryId: "main",
            StartedAt: start,
            FinishedAt: end,
            PlannedCount: 10,
            CompletedCount: 10,
            CopiedCount: 8,
            SkippedCount: 2,
            FailedCount: 0,
            TotalBytes: 1024,
            BytesTransferred: 1024,
            CurrentItem: null,
            ErrorCode: null,
            ErrorMessage: null));

        remoteService.ObserveTaskTerminal(new ServerTaskStatus(
            TaskId: "task-transfer-1",
            Kind: ServerTaskKind.AndroidSync,
            State: ServerTaskState.Failed,
            LibraryId: "main",
            StartedAt: start,
            FinishedAt: end,
            PlannedCount: 5,
            CompletedCount: 3,
            CopiedCount: 2,
            SkippedCount: 1,
            FailedCount: 2,
            TotalBytes: 2048,
            BytesTransferred: 1024,
            CurrentItem: null,
            ErrorCode: "SYNC_FAILED",
            ErrorMessage: "connection reset"));

        await WaitUntilAsync(() =>
            fake.Calls.Any(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "backup.batch")
            && fake.Calls.Any(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "transfer.batch")
            && fake.Calls.Any(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "error.operation"), ct);

        RecordedCall backupCall = fake.Calls.First(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "backup.batch");
        backupCall.Payload!["id"]!.GetValue<string>().ShouldBe("task-backup-1");
        backupCall.Payload["fields"]!["media_total"]!.GetValue<int>().ShouldBe(10);
        backupCall.Payload["fields"]!["media_success"]!.GetValue<int>().ShouldBe(8);
        backupCall.Payload["fields"]!["media_skipped"]!.GetValue<int>().ShouldBe(2);
        backupCall.Payload["fields"]!["success"]!.GetValue<bool>().ShouldBeTrue();

        RecordedCall transferCall = fake.Calls.First(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "transfer.batch");
        transferCall.Payload!["id"]!.GetValue<string>().ShouldBe("task-transfer-1");
        transferCall.Payload["fields"]!["success"]!.GetValue<bool>().ShouldBeFalse();

        RecordedCall errCall = fake.Calls.First(c => c.Action == "observe" && c.Payload?["name"]?.GetValue<string>() == "error.operation");
        errCall.Payload!["fields"]!["error_code"]!.GetValue<string>().ShouldBe("SYNC_FAILED");
        errCall.Payload["fields"]!["stage"]!.GetValue<string>().ShouldBe("AndroidSync");
    }

    [Fact]
    public void WebFrontendAssets_WireStartupUiPolicyLocksAndLocaleKeys()
    {
        string repoRoot = FindRepoRoot();
        string wwwroot = Path.Combine(repoRoot, "src", "PicHarbor.Server", "wwwroot");

        string apiJs = File.ReadAllText(Path.Combine(wwwroot, "js", "api.js"));
        apiJs.ShouldContain("/api/remote/startup-ui");
        apiJs.ShouldContain("/api/remote/startup-ui/ack");
        apiJs.ShouldContain("/api/remote/policy");
        apiJs.ShouldContain("/api/remote/hint");

        string mainJs = File.ReadAllText(Path.Combine(wwwroot, "js", "main.js"));
        mainJs.ShouldContain("checkPendingRemoteStartupUi");
        mainJs.ShouldContain("showRemoteDialog");

        string settingsJs = File.ReadAllText(Path.Combine(wwwroot, "js", "views", "settings-view.js"));
        settingsJs.ShouldContain("refreshRemotePolicy");
        settingsJs.ShouldContain("showPolicyLockedHint");
        settingsJs.ShouldContain("RemoteSettingLockedHint");

        foreach (string lang in new[] { "zh-CN", "en-US", "zh-HK" })
        {
            string localeJson = File.ReadAllText(Path.Combine(wwwroot, "locales", $"{lang}.json"));
            localeJson.ShouldContain("RemoteSettingLockedHint");
            localeJson.ShouldContain("POLICY_LOCKED");
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for expected remote runtime call.");
            }
            await Task.Delay(25, ct);
        }
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "PicHarbor.sln"))) return dir;
            dir = Path.GetDirectoryName(dir) ?? "";
        }
        throw new DirectoryNotFoundException("Could not locate PicHarbor.sln.");
    }

    private sealed record RecordedCall(string Action, JsonObject? Payload);

    private sealed class RecordingRemoteRuntime(
        JsonObject? startupResponse = null,
        JsonObject? resolveResponse = null) : IRemoteMoreRuntime
    {
        public ConcurrentQueue<RecordedCall> Calls { get; } = new();

        public Task<JsonObject> CallAsync(string action, JsonObject? payload = null, CancellationToken ct = default)
        {
            Calls.Enqueue(new RecordedCall(action, payload?.DeepClone().AsObject()));
            JsonObject response = action switch
            {
                "startup" when startupResponse is not null => startupResponse.DeepClone().AsObject(),
                "resolve" when resolveResponse is not null => resolveResponse.DeepClone().AsObject(),
                _ => new JsonObject { ["ok"] = true }
            };
            return Task.FromResult(response);
        }
    }
}
