using System.Net;
using System.Text.Json;
using PicHarbor.Server;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class AuthFlowTests
{
    [Fact]
    public async Task AuthLifecycle_EnforcesLoginCookieAndLogoutRevocation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out CookieContainer cookies);

        // Health is public.
        HttpResponseMessage health = await client.GetAsync("/api/health", ct);
        health.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Unauthenticated API call is rejected with stable error code.
        HttpResponseMessage unauth = await client.GetAsync("/api/libraries", ct);
        unauth.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (JsonDocument doc = JsonDocument.Parse(await unauth.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_REQUIRED");
        }

        // Wrong password is rejected.
        HttpResponseMessage wrong = await host.LoginAsync(client, "wrong-password", ct);
        wrong.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (JsonDocument doc = JsonDocument.Parse(await wrong.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_INVALID_CREDENTIALS");
        }

        // Correct login sets HttpOnly cookie and grants access.
        HttpResponseMessage login = await host.LoginAsync(client, ServerTestHost.TestPassword, ct);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        string setCookie = string.Join(";", login.Headers.GetValues("Set-Cookie"));
        setCookie.ShouldContain(SessionStore.CookieName);
        setCookie.ToLowerInvariant().ShouldContain("httponly");
        cookies.GetCookies(host.BaseAddress)[SessionStore.CookieName].ShouldNotBeNull();

        HttpResponseMessage session = await client.GetAsync("/api/auth/session", ct);
        session.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage libraries = await client.GetAsync("/api/libraries", ct);
        libraries.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Logout revokes the session.
        HttpResponseMessage logout = await client.PostAsync("/api/auth/logout", content: null, ct);
        logout.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage afterLogout = await client.GetAsync("/api/libraries", ct);
        afterLogout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void WideBindServerMode_RefusesStartWithoutValidPasswordHash()
    {
        var missingHash = new ServerOptions
        {
            BindMode = ServerOptions.ModeServer,
            PasswordHash = ""
        };
        Should.Throw<InvalidOperationException>(() => PicHarborServerApp.ValidateOptions(missingHash));

        var plaintextNotHash = new ServerOptions
        {
            BindMode = ServerOptions.ModeServer,
            PasswordHash = "not-a-valid-hash"
        };
        Should.Throw<InvalidOperationException>(() => PicHarborServerApp.ValidateOptions(plaintextNotHash));

        var validServer = new ServerOptions
        {
            BindMode = ServerOptions.ModeServer,
            PasswordHash = PasswordHasher.Hash("secret", iterations: 10_000)
        };
        Should.NotThrow(() => PicHarborServerApp.ValidateOptions(validServer));
        validServer.ResolveBindHost().ShouldBe("0.0.0.0");

        var defaultLocal = new ServerOptions();
        Should.NotThrow(() => PicHarborServerApp.ValidateOptions(defaultLocal));
        defaultLocal.ResolveBindHost().ShouldBe("127.0.0.1");
    }
}
