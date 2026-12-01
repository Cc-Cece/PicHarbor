using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class WebFrontendTests
{
    [Fact]
    public async Task StaticFrontendAssets_AreServedPubliclyWithoutExternalCdnLinks()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        HttpResponseMessage root = await client.GetAsync("/", ct);
        root.StatusCode.ShouldBe(HttpStatusCode.OK);
        root.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        string html = await root.Content.ReadAsStringAsync(ct);
        html.ShouldContain("/app.css");
        html.ShouldContain("/i18n.js");
        html.ShouldContain("/app.js");
        html.ShouldNotContain("https://");
        html.ShouldNotContain("http://");

        foreach (string asset in new[] { "/app.css", "/i18n.js", "/app.js" })
        {
            HttpResponseMessage resp = await client.GetAsync(asset, ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task LocaleFiles_AreValidJsonWithIdenticalKeyParityAcrossAllThreeLocales()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        var topKeysByLocale = new Dictionary<string, HashSet<string>>();
        var errorKeysByLocale = new Dictionary<string, HashSet<string>>();

        foreach (string locale in new[] { "zh-CN", "en-US", "zh-HK" })
        {
            HttpResponseMessage resp = await client.GetAsync($"/locales/{locale}.json", ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            var topKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                topKeys.Add(p.Name);
            }

            var errKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty p in doc.RootElement.GetProperty("errors").EnumerateObject())
            {
                errKeys.Add(p.Name);
            }

            topKeysByLocale[locale] = topKeys;
            errorKeysByLocale[locale] = errKeys;
        }

        topKeysByLocale["en-US"].ShouldBe(topKeysByLocale["zh-CN"]);
        topKeysByLocale["zh-HK"].ShouldBe(topKeysByLocale["zh-CN"]);
        errorKeysByLocale["en-US"].ShouldBe(errorKeysByLocale["zh-CN"]);
        errorKeysByLocale["zh-HK"].ShouldBe(errorKeysByLocale["zh-CN"]);
    }

    [Fact]
    public async Task ProtectedApiAndGalleryAssets_RemainAuthGated()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        foreach (string path in new[] { "/api/auth/session", "/api/libraries", "/api/tasks", "/gallery-assets/gallery.js" })
        {
            HttpResponseMessage resp = await client.GetAsync(path, ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_REQUIRED");
        }
    }

    [Fact]
    public async Task WebV2Shell_ExposesPrimaryTabsSettingsSectionsViewerOverlayAndLiveHooks()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string html = await (await client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        string js = await (await client.GetAsync("/app.js", ct)).Content.ReadAsStringAsync(ct);

        // 4 primary tabs mirroring WPF
        html.ShouldContain("data-tab=\"backup\"");
        html.ShouldContain("data-tab=\"gallery\"");
        html.ShouldContain("data-tab=\"sync\"");
        html.ShouldContain("data-tab=\"settings\"");

        // 5 Settings sections
        html.ShouldContain("id=\"settings-sec-backup\"");
        html.ShouldContain("id=\"settings-sec-gallery\"");
        html.ShouldContain("id=\"settings-sec-sync\"");
        html.ShouldContain("id=\"settings-sec-security\"");
        html.ShouldContain("id=\"settings-sec-other\"");

        // Viewer overlay, Live Photo playback, Year scrubber, Pending list, First-run setup, Google Photos flow
        html.ShouldContain("id=\"viewerOverlay\"");
        html.ShouldContain("id=\"vLiveBadge\"");
        html.ShouldContain("id=\"vLiveVideo\"");
        html.ShouldContain("id=\"yearScrubber\"");
        html.ShouldContain("data-category=\"pending\"");
        html.ShouldContain("id=\"setupForm\"");
        html.ShouldContain("id=\"gpLoginForm\"");
        html.ShouldContain("id=\"gpBookmarkletLink\"");
        html.ShouldContain("name=\"gpStrategy\"");
        html.ShouldContain("name=\"gpAlbumMode\"");

        // Live Photo hover / touch long-press / DPR thumbnail sizing / bookmarklet hooks in app.js
        js.ShouldContain("startLivePlayback");
        js.ShouldContain("refreshBookmarklet");
        js.ShouldContain("oauth_token");
        js.ShouldContain("resolveThumbPreset");
        js.ShouldContain("devicePixelRatio");
        js.ShouldContain("/api/auth/status");
        js.ShouldContain("/api/settings");
        js.ShouldContain("/api/google-photos/estimate");
    }
}
