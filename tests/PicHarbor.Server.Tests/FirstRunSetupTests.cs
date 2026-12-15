using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.Server.Auth;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class FirstRunSetupTests
{
    [Fact]
    public async Task FirstRunSetup_CompletesPersistsAutoSignsInAndBlocksRepeatSetup()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string sharedDataDir = Path.Combine(Path.GetTempPath(), "picharbor-setup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sharedDataDir);

        try
        {
            await using ServerTestHost host = await ServerTestHost.StartAsync(
                ct,
                configureOptions: opts =>
                {
                    opts.PasswordHash = "";
                    opts.DataDir = sharedDataDir;
                });

            using HttpClient client = host.CreateClient(out _);

            // 1. Unconfigured local server reports setupRequired = true
            HttpResponseMessage statusBefore = await client.GetAsync("/api/auth/status", ct);
            statusBefore.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await statusBefore.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("setupRequired").GetBoolean().ShouldBeTrue();
                doc.RootElement.GetProperty("authenticated").GetBoolean().ShouldBeFalse();
            }

            // 2. Short password rejected with 400 PASSWORD_TOO_SHORT
            HttpResponseMessage shortResp = await client.PostAsJsonAsync("/api/auth/setup", new { password = "short" }, ct);
            shortResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            using (JsonDocument doc = JsonDocument.Parse(await shortResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PASSWORD_TOO_SHORT");
            }

            // 3. Valid password succeeds, auto-signs in, and persists server-settings.json
            const string chosenPassword = "first-run-strong-pass";
            HttpResponseMessage setupResp = await client.PostAsJsonAsync("/api/auth/setup", new { password = chosenPassword }, ct);
            setupResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await setupResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("setupRequired").GetBoolean().ShouldBeFalse();
                doc.RootElement.GetProperty("authenticated").GetBoolean().ShouldBeTrue();
            }

            File.Exists(Path.Combine(sharedDataDir, ServerPasswordStore.SettingsFileName)).ShouldBeTrue();

            // Auto-signed-in cookie works immediately for protected APIs
            HttpResponseMessage libsResp = await client.GetAsync("/api/libraries", ct);
            libsResp.StatusCode.ShouldBe(HttpStatusCode.OK);

            // 4. Second setup attempt is rejected with 409 AUTH_ALREADY_CONFIGURED
            HttpResponseMessage secondResp = await client.PostAsJsonAsync("/api/auth/setup", new { password = "another-strong-pass" }, ct);
            secondResp.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            using (JsonDocument doc = JsonDocument.Parse(await secondResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_ALREADY_CONFIGURED");
            }

            // 5. Fresh client can log in with the newly set password
            using HttpClient freshClient = host.CreateClient(out _);
            HttpResponseMessage loginResp = await host.LoginAsync(freshClient, chosenPassword, ct);
            loginResp.StatusCode.ShouldBe(HttpStatusCode.OK);

            // 6. Restarting server with same DataDir and no env/config hash loads persisted hash
            await using ServerTestHost restarted = await ServerTestHost.StartAsync(
                ct,
                configureOptions: opts =>
                {
                    opts.PasswordHash = "";
                    opts.DataDir = sharedDataDir;
                });

            using HttpClient restartClient = restarted.CreateClient(out _);
            HttpResponseMessage restartStatus = await restartClient.GetAsync("/api/auth/status", ct);
            restartStatus.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await restartStatus.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("setupRequired").GetBoolean().ShouldBeFalse();
                doc.RootElement.GetProperty("authenticated").GetBoolean().ShouldBeFalse();
            }

            (await restarted.LoginAsync(restartClient, chosenPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 7. Explicit env/config hash takes precedence over persisted hash
            const string envPassword = "env-override-password-99";
            string envHash = PasswordHasher.Hash(envPassword, iterations: 10_000);
            await using ServerTestHost envHost = await ServerTestHost.StartAsync(
                ct,
                configureOptions: opts =>
                {
                    opts.PasswordHash = envHash;
                    opts.DataDir = sharedDataDir;
                });

            using HttpClient envClient = envHost.CreateClient(out _);
            (await envHost.LoginAsync(envClient, chosenPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await envHost.LoginAsync(envClient, envPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            if (Directory.Exists(sharedDataDir))
            {
                Directory.Delete(sharedDataDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task FirstRunSetup_RejectsNonLoopbackRequests()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: s => s.Replace(ServiceDescriptor.Singleton<ISetupOriginChecker>(new NonLoopbackOriginChecker())),
            configureOptions: opts => opts.PasswordHash = "");

        using HttpClient client = host.CreateClient(out _);
        HttpResponseMessage resp = await client.PostAsJsonAsync("/api/auth/setup", new { password = "valid-password-123" }, ct);
        resp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_SETUP_FORBIDDEN");
    }

    private sealed class NonLoopbackOriginChecker : ISetupOriginChecker
    {
        public bool IsLoopback(HttpContext context) => false;
    }
}
