using Xunit;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PicHarbor.Core.Device;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Vault;
using PicHarbor.Server.WatchFolder;

namespace PicHarbor.Server.Tests;

public sealed class ServerFeaturesTests
{
    [Fact]
    public async Task WatchFolderImporter_FlattenMirrorDeduplicationAndSourcePolicies()
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-wf-test-" + Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(root, "archive");
        string watch = Path.Combine(root, "watch");
        Directory.CreateDirectory(archive);
        Directory.CreateDirectory(Path.Combine(watch, "TripA"));

        try
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string img1 = Path.Combine(watch, "TripA", "sample1.jpg");
            byte[] payload1 = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0xFF, 0xD9];
            await File.WriteAllBytesAsync(img1, payload1, ct);

            // 1. Mirror mode + move policy
            WatchFolderImportResult res1 = await WatchFolderImporter.ImportDirectoryAsync(
                watch, archive, organizeScheme: "month", subdirMode: "mirror", sourcePolicy: "move", stabilityDelayMs: 0, cancellationToken: ct);
            Assert.Single(res1.Added);
            Assert.Empty(res1.Duplicates);
            Assert.Empty(res1.Failed);
            Assert.StartsWith("Inbox/TripA/", res1.Added[0].DestRelativePath, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(img1));
            Assert.True(File.Exists(Path.Combine(watch, WatchFolderImporter.ProcessedSubfolderName, "TripA", "sample1.jpg")));

            // 2. Duplicate content with different filename + delete policy -> detected by SHA-256 dedup & deleted
            string imgDup = Path.Combine(watch, "duplicate_copy.jpg");
            await File.WriteAllBytesAsync(imgDup, payload1, ct);
            WatchFolderImportResult res2 = await WatchFolderImporter.ImportDirectoryAsync(
                watch, archive, organizeScheme: "month", subdirMode: "flatten", sourcePolicy: "delete", stabilityDelayMs: 0, cancellationToken: ct);
            Assert.Empty(res2.Added);
            Assert.Single(res2.Duplicates);
            Assert.False(File.Exists(imgDup));

            // 3. New content + flatten mode + keep policy -> source remains, archive path directly under Inbox/<date>/
            string img2 = Path.Combine(watch, "TripA", "sample2.jpg");
            byte[] payload2 = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x02, 0x02, 0x00, 0x00, 0x02, 0xFF, 0xD9];
            await File.WriteAllBytesAsync(img2, payload2, ct);
            WatchFolderImportResult res3 = await WatchFolderImporter.ImportDirectoryAsync(
                watch, archive, organizeScheme: "month", subdirMode: "flatten", sourcePolicy: "keep", stabilityDelayMs: 0, cancellationToken: ct);
            Assert.Single(res3.Added);
            Assert.StartsWith("Inbox/", res3.Added[0].DestRelativePath, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("TripA", res3.Added[0].DestRelativePath!, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(img2));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void UnlockSessionLeaseStore_IndependentSessionsAndPhysicalLockOnLastExpiry()
    {
        var store = new UnlockSessionLeaseStore();
        DateTimeOffset t0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        store.Grant("session-a", durationMinutes: 5, nowUtc: t0);
        store.Grant("session-b", durationMinutes: 30, nowUtc: t0);

        Assert.True(store.IsSessionUnlocked("session-a", t0.AddMinutes(4)));
        Assert.True(store.IsSessionUnlocked("session-b", t0.AddMinutes(4)));
        Assert.False(store.IsSessionUnlocked("session-c", t0.AddMinutes(4))); // Second machine's new session starts locked

        // At +6 min: session-a expired, session-b still active -> do NOT physically lock archive yet
        Assert.False(store.PruneExpiredAndShouldPhysicalLock(t0.AddMinutes(6)));
        Assert.False(store.IsSessionUnlocked("session-a", t0.AddMinutes(6)));
        Assert.True(store.IsSessionUnlocked("session-b", t0.AddMinutes(6)));

        // At +31 min: last active session (session-b) expired -> physically re-lock archive
        Assert.True(store.PruneExpiredAndShouldPhysicalLock(t0.AddMinutes(31)));
        Assert.False(store.PruneExpiredAndShouldPhysicalLock(t0.AddMinutes(32))); // Does not re-trigger once empty

        // Unlimited duration (0) never expires
        store.Grant("session-unlimited", durationMinutes: 0, nowUtc: t0);
        Assert.True(store.IsSessionUnlocked("session-unlimited", t0.AddYears(10)));
        Assert.False(store.PruneExpiredAndShouldPhysicalLock(t0.AddYears(10)));
    }

    [Fact]
    public void ApiTokenService_StoresOnlyHash_ValidatesAndRevokes()
    {
        string dataDir = Path.Combine(Path.GetTempPath(), "picharbor-tok-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        try
        {
            var opts = new ServerOptions { DataDir = dataDir };
            var settingsStore = new ServerSettingsStore(opts);
            var tokenService = new ApiTokenService(settingsStore);

            GeneratedApiToken created = tokenService.CreateToken("NAS Script");
            Assert.StartsWith(ApiTokenService.TokenPrefix, created.PlaintextToken, StringComparison.Ordinal);

            // Plaintext token MUST NEVER appear in server-settings.json on disk
            string rawJson = File.ReadAllText(settingsStore.SettingsPath);
            Assert.DoesNotContain(created.PlaintextToken, rawJson, StringComparison.Ordinal);
            Assert.Contains(ApiTokenService.ComputeSha256Hex(created.PlaintextToken), rawJson, StringComparison.OrdinalIgnoreCase);

            Assert.True(tokenService.TryValidate(created.PlaintextToken, out PersistedApiToken? matched));
            Assert.NotNull(matched);
            Assert.Equal("NAS Script", matched!.Name);
            Assert.False(tokenService.TryValidate(created.PlaintextToken + "x", out _));

            Assert.True(tokenService.RevokeToken(created.Id));
            Assert.False(tokenService.TryValidate(created.PlaintextToken, out _));
        }
        finally
        {
            try { Directory.Delete(dataDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ServerCliOptions_ParsesFlagsAndAppliesRuntimeOverrides()
    {
        ServerCliOptions defaults = ServerCliOptions.Parse([]);
        Assert.True(defaults.ResolveSilentMode(isDocker: false));
        Assert.False(defaults.ResolveSilentMode(isDocker: true));
        Assert.True(defaults.ResolveShouldOpenBrowser(isHeaded: true));
        Assert.False(defaults.ResolveShouldOpenBrowser(isHeaded: false));

        ServerCliOptions autostart = ServerCliOptions.Parse(["--autostart"]);
        Assert.True(autostart.ResolveSilentMode(isDocker: false));
        Assert.False(autostart.ResolveShouldOpenBrowser(isHeaded: true));

        ServerCliOptions custom = ServerCliOptions.Parse(["--console", "--no-browser", "--port", "6090", "--bind=server", "--data-dir", "/tmp/ph", "--portable"]);
        Assert.False(custom.ResolveSilentMode(isDocker: false));
        Assert.False(custom.ResolveShouldOpenBrowser(isHeaded: true));
        Assert.True(custom.Portable);

        var opts = new ServerOptions();
        custom.ApplyRuntimeOverrides(opts);
        Assert.Equal(6090, opts.Port);
        Assert.Equal(ServerOptions.ModeServer, opts.BindMode);
        Assert.Equal("/tmp/ph", opts.DataDir);

        Assert.Equal("8000", DeviceCodeIdentity.GetPhoneLastFour("+86 138-0013-8000"));
    }

    [Fact]
    public async Task StopEndpoint_RequiresAuthenticationAndTriggersGracefulShutdown()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        // Unauthenticated request must be rejected with 401
        HttpResponseMessage unauth = await client.PostAsync("/api/server/stop", content: null, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Authenticated request returns 200 immediately and then triggers ApplicationStopping
        HttpResponseMessage login = await host.LoginAsync(client, ServerTestHost.TestPassword, ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        IHostApplicationLifetime lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        var stoppingTriggered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration reg = lifetime.ApplicationStopping.Register(() => stoppingTriggered.TrySetResult());

        HttpResponseMessage resp = await client.PostAsync("/api/server/stop", content: null, ct);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        Assert.True(doc.RootElement.GetProperty("stopping").GetBoolean());

        Task completed = await Task.WhenAny(stoppingTriggered.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
        Assert.Same(stoppingTriggered.Task, completed);
    }
}
