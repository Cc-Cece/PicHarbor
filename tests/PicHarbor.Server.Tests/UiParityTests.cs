using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PicHarbor.Server.Auth;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class UiParityTests
{
    [Fact]
    public void SessionStore_PersistsHashesAcrossRestart_AndRevokesOnLogoutOrRevokeAll()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "picharbor-sess-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string sessionFile = Path.Combine(tempDir, SessionStore.FileName);
        try
        {
            var store1 = new SessionStore(TimeSpan.FromHours(12), persistencePath: sessionFile);
            SessionInfo s1 = store1.Create();
            SessionInfo s2 = store1.Create();

            File.Exists(sessionFile).ShouldBeTrue();
            string rawJson = File.ReadAllText(sessionFile);
            rawJson.ShouldNotContain(s1.Token);
            rawJson.ShouldNotContain(s2.Token);
            rawJson.ShouldContain(SessionStore.HashToken(s1.Token));

            // Simulate server restart
            var store2 = new SessionStore(TimeSpan.FromHours(12), persistencePath: sessionFile);
            store2.TryValidate(s1.Token, out _).ShouldBeTrue();
            store2.TryValidate(s2.Token, out _).ShouldBeTrue();

            store2.Revoke(s1.Token);
            store2.TryValidate(s1.Token, out _).ShouldBeFalse();
            store2.TryValidate(s2.Token, out _).ShouldBeTrue();

            // Simulate another restart after RevokeAll
            store2.RevokeAll();
            var store3 = new SessionStore(TimeSpan.FromHours(12), persistencePath: sessionFile);
            store3.TryValidate(s2.Token, out _).ShouldBeFalse();
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ChangePassword_RevokesOtherSessions_AndKeepsCurrentBrowserSignedIn()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);

        using HttpClient browserA = host.CreateClient(out _);
        using HttpClient browserB = host.CreateClient(out _);
        (await host.LoginAsync(browserA, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.LoginAsync(browserB, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        const string newPassword = "new-strong-password-456";
        HttpResponseMessage changeResp = await browserA.PostAsJsonAsync("/api/auth/change-password", new
        {
            currentPassword = ServerTestHost.TestPassword,
            newPassword
        }, ct);
        changeResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Q1: browserA received a fresh cookie and stays authenticated; browserB is kicked out.
        (await browserA.GetAsync("/api/auth/session", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await browserB.GetAsync("/api/auth/session", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task LoginHelperEndpoints_And_PclIconSprite_WorkAsExpected()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);

        // SVG sprite is public (accessible before login)
        using HttpClient anon = host.CreateClient(out _);
        HttpResponseMessage spriteResp = await anon.GetAsync("/icons/pcl-icons.svg", ct);
        spriteResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        string spriteSvg = await spriteResp.Content.ReadAsStringAsync(ct);
        spriteSvg.ShouldContain("id=\"pcl-gallery\"");
        spriteSvg.ShouldContain("id=\"pcl-launch\"");
        spriteSvg.ShouldContain("id=\"pcl-pairing\"");

        // Login helper metadata & download/redirect
        using HttpClient authed = host.CreateClient(out _);
        (await host.LoginAsync(authed, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage infoResp = await authed.GetAsync("/api/google-photos/login-helper", ct);
        infoResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject info = JsonNode.Parse(await infoResp.Content.ReadAsStringAsync(ct))!.AsObject();
        info["platforms"]!.AsArray().Count.ShouldBe(3);
        foreach (JsonNode? entry in info["platforms"]!.AsArray())
        {
            JsonObject platformInfo = entry!.AsObject();
            string fileName = platformInfo["fileName"]!.GetValue<string>();
            platformInfo["fallbackReleaseUrl"]!.GetValue<string>().ShouldEndWith("/" + fileName);
        }

        HttpResponseMessage unknownResp = await authed.GetAsync("/api/google-photos/login-helper/solaris", ct);
        unknownResp.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Every platform either downloads locally as an attachment (the
        // extensionless Linux helper must save as a file, never render as a
        // page) or redirects to the GitHub fallback for the same file name.
        foreach ((string platform, string fileName) in new[]
        {
            ("windows", "picharbor-login-helper.exe"),
            ("macos", "PicHarborLoginHelper-macos.zip"),
            ("linux", "picharbor-login-helper")
        })
        {
            HttpResponseMessage dlResp = await authed.GetAsync($"/api/google-photos/login-helper/{platform}", ct);
            if (dlResp.StatusCode == HttpStatusCode.OK)
            {
                dlResp.Content.Headers.ContentDisposition.ShouldNotBeNull();
                dlResp.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
                dlResp.Content.Headers.ContentDisposition!.FileName!.ShouldContain(fileName);
                (await dlResp.Content.ReadAsByteArrayAsync(ct)).Length.ShouldBeGreaterThan(0);
            }
            else
            {
                dlResp.StatusCode.ShouldBe(HttpStatusCode.Found);
                dlResp.Headers.Location.ShouldNotBeNull();
                dlResp.Headers.Location!.ToString().ShouldEndWith("/" + fileName);
            }
        }
    }
}
