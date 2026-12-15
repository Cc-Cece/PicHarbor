using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class SetupWizardTests
{
    [Fact]
    public async Task UninitializedServer_BindsWideMode_GatesFunctionalApisWith503_AndPersistsCompletionAcrossRestart()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string sharedDataDir = Path.Combine(Path.GetTempPath(), "picharbor-wizard-test-" + Guid.NewGuid().ToString("N"));
        string archiveDir = Path.Combine(sharedDataDir, "my-archive");
        Directory.CreateDirectory(sharedDataDir);
        Directory.CreateDirectory(Path.Combine(archiveDir, ".picharbor"));

        try
        {
            await using (ServerTestHost host = await ServerTestHost.StartAsync(
                ct,
                configureOptions: opts =>
                {
                    opts.PasswordHash = "";
                    opts.DataDir = sharedDataDir;
                    opts.Libraries = [];
                }))
            {
                // Uninitialized server unconditionally binds 0.0.0.0 (server mode)
                ServerOptions opts = host.Services.GetRequiredService<ServerOptions>();
                opts.BindMode.ShouldBe(ServerOptions.ModeServer);

                using HttpClient client = host.CreateClient(out _);

                // /api/auth/status reports initialized = false
                HttpResponseMessage authStatus = await client.GetAsync("/api/auth/status", ct);
                authStatus.StatusCode.ShouldBe(HttpStatusCode.OK);
                using (JsonDocument doc = JsonDocument.Parse(await authStatus.Content.ReadAsStringAsync(ct)))
                {
                    doc.RootElement.GetProperty("initialized").GetBoolean().ShouldBeFalse();
                    doc.RootElement.GetProperty("setupRequired").GetBoolean().ShouldBeTrue();
                }

                // Functional APIs return 503 SERVER_NOT_INITIALIZED (no stack trace)
                foreach (string gatedPath in new[] { "/api/libraries", "/api/server/tokens", "/api/tasks" })
                {
                    HttpResponseMessage gated = await client.GetAsync(gatedPath, ct);
                    gated.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
                    using JsonDocument doc = JsonDocument.Parse(await gated.Content.ReadAsStringAsync(ct));
                    doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("SERVER_NOT_INITIALIZED");
                }

                // Wizard status accessible unauthenticated while uninitialized, pre-selecting server mode
                HttpResponseMessage wizStatus = await client.GetAsync("/api/wizard/status", ct);
                wizStatus.StatusCode.ShouldBe(HttpStatusCode.OK);
                using (JsonDocument doc = JsonDocument.Parse(await wizStatus.Content.ReadAsStringAsync(ct)))
                {
                    doc.RootElement.GetProperty("initialized").GetBoolean().ShouldBeFalse();
                    doc.RootElement.GetProperty("savedBindMode").GetString().ShouldBe("server");
                }

                // Probe detects existing .picharbor archive
                HttpResponseMessage probeResp = await client.PostAsJsonAsync("/api/wizard/probe-archive", new { path = archiveDir }, ct);
                probeResp.StatusCode.ShouldBe(HttpStatusCode.OK);
                using (JsonDocument doc = JsonDocument.Parse(await probeResp.Content.ReadAsStringAsync(ct)))
                {
                    doc.RootElement.GetProperty("hasExistingArchive").GetBoolean().ShouldBeTrue();
                }

                // Apply completes setup, persists SetupCompleted=true, and auto-signs in
                HttpResponseMessage applyResp = await client.PostAsJsonAsync("/api/wizard/apply", new
                {
                    newPassword = "wizard-strong-password-1",
                    port = opts.Port,
                    bindMode = "server",
                    archivePath = archiveDir
                }, ct);
                applyResp.StatusCode.ShouldBe(HttpStatusCode.OK);
                using (JsonDocument doc = JsonDocument.Parse(await applyResp.Content.ReadAsStringAsync(ct)))
                {
                    doc.RootElement.GetProperty("initialized").GetBoolean().ShouldBeTrue();
                    doc.RootElement.GetProperty("archiveChanged").GetBoolean().ShouldBeTrue();
                }

                // Functional APIs now unlocked with auto-issued session cookie
                HttpResponseMessage libsAfter = await client.GetAsync("/api/libraries", ct);
                libsAfter.StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            // Restart with same DataDir: remains initialized
            await using ServerTestHost restarted = await ServerTestHost.StartAsync(
                ct,
                configureOptions: opts =>
                {
                    opts.PasswordHash = "";
                    opts.DataDir = sharedDataDir;
                    opts.Libraries = [];
                });
            using HttpClient client2 = restarted.CreateClient(out _);
            HttpResponseMessage statusAfterRestart = await client2.GetAsync("/api/auth/status", ct);
            using (JsonDocument doc = JsonDocument.Parse(await statusAfterRestart.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("initialized").GetBoolean().ShouldBeTrue();
                doc.RootElement.GetProperty("setupRequired").GetBoolean().ShouldBeFalse();
            }
        }
        finally
        {
            try { Directory.Delete(sharedDataDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void EnvPasswordPreProvision_HashesIntoSettingsWithoutOverwritingExisting_AndKeepsWizardUninitialized()
    {
        string dataDir = Path.Combine(Path.GetTempPath(), "picharbor-env-pre-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        try
        {
            var opts = new ServerOptions { DataDir = dataDir, PasswordHash = "" };
            var store = new ServerSettingsStore(opts);

            // First call hashes PICHARBOR_PASSWORD into settings while leaving SetupCompleted = false
            bool applied = ServerLaunchManager.TryApplyEnvPasswordPreProvision(opts, store, "env-initial-pass-123");
            applied.ShouldBeTrue();

            PersistedServerSettings snap = store.Snapshot();
            PasswordHasher.IsValidFormat(snap.PasswordHash).ShouldBeTrue();
            PasswordHasher.Verify("env-initial-pass-123", snap.PasswordHash!).ShouldBeTrue();
            snap.ServerOnly?.SetupCompleted.ShouldBe(false);
            ServerLaunchManager.IsInitialized(opts, snap).ShouldBeFalse();

            // Second call with a different password must NOT overwrite the stored password
            bool overwritten = ServerLaunchManager.TryApplyEnvPasswordPreProvision(opts, store, "different-pass-999");
            overwritten.ShouldBeFalse();
            PasswordHasher.Verify("env-initial-pass-123", store.Snapshot().PasswordHash!).ShouldBeTrue();
        }
        finally
        {
            try { Directory.Delete(dataDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RerunWizard_RequiresAuth_VerifiesCurrentPassword_RevokesOtherSessions_AndKeepsInitialized()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient clientA = host.CreateClient(out _);
        using HttpClient clientB = host.CreateClient(out _);

        // Unauthenticated requests to wizard endpoints rejected with 401
        (await clientA.GetAsync("/api/wizard/status", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await clientA.PostAsJsonAsync("/api/wizard/apply", new { port = 5080 }, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Log in on both devices
        (await host.LoginAsync(clientA, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.LoginAsync(clientB, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Password verification endpoint
        (await clientA.PostAsJsonAsync("/api/wizard/verify-password", new { currentPassword = "wrong-password" }, ct))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await clientA.PostAsJsonAsync("/api/wizard/verify-password", new { currentPassword = ServerTestHost.TestPassword }, ct))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // Attempting password change without currentPassword rejected
        (await clientA.PostAsJsonAsync("/api/wizard/apply", new { newPassword = "new-wizard-pass-456" }, ct))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Valid password + archive change with currentPassword succeeds, keeps clientA logged in, signs out clientB
        string newArchive = Path.Combine(host.TempRoot, "switched-archive");
        Directory.CreateDirectory(newArchive);
        HttpResponseMessage okResp = await clientA.PostAsJsonAsync("/api/wizard/apply", new
        {
            currentPassword = ServerTestHost.TestPassword,
            newPassword = "new-wizard-pass-456",
            archivePath = newArchive
        }, ct);
        okResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("initialized").GetBoolean().ShouldBeTrue();
            doc.RootElement.GetProperty("passwordChanged").GetBoolean().ShouldBeTrue();
            doc.RootElement.GetProperty("archiveChanged").GetBoolean().ShouldBeTrue();
        }

        // clientA still authenticated; clientB signed out
        (await clientA.GetAsync("/api/auth/session", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await clientB.GetAsync("/api/auth/session", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WizardFrontend_ExposesAboutRerunButton_CollapsedSensitiveSteps_AndLauncherSetupCheck()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string html = await (await client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        string wizardJs = await (await client.GetAsync("/js/components/setup-wizard.js", ct)).Content.ReadAsStringAsync(ct);

        html.ShouldContain("id=\"setupWizardOverlay\"");
        html.ShouldContain("id=\"aboutRerunWizardBtn\"");

        wizardJs.ShouldContain("wizCollapsedPassword");
        wizardJs.ShouldContain("wizCollapsedArchive");
        wizardJs.ShouldContain("wizExpandPasswordBtn");
        wizardJs.ShouldContain("wizExpandArchiveBtn");
        wizardJs.ShouldContain("WizardCollapseWarn");
        wizardJs.ShouldContain("WizardPasswordConsequence");
        wizardJs.ShouldContain("WizardArchiveConsequence");
        wizardJs.ShouldContain("wizardApi.verifyPassword");
        wizardJs.ShouldContain("wizardApi.probeArchive");
        wizardJs.ShouldContain("wizardApi.apply");

        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir) && !File.Exists(Path.Combine(dir, "PicHarbor.sln")))
        {
            dir = Directory.GetParent(dir)?.FullName;
        }
        dir.ShouldNotBeNull();
        string macScript = File.ReadAllText(Path.Combine(dir!, "scripts", "package-macos-app.sh"));
        macScript.ShouldContain("exec \"$SERVER\"");
        macScript.ShouldContain("PicHarborLoginHelper.app");
    }
}
