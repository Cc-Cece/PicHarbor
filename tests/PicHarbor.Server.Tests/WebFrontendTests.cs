using System.Net;
using System.Text.Json;
using System.Xml.Linq;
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
        html.ShouldContain("/js/main.js");
        html.ShouldNotContain("https://");
        html.ShouldNotContain("http://");

        foreach (string asset in new[]
        {
            "/app.css",
            "/js/main.js",
            "/js/api.js",
            "/js/i18n.js",
            "/js/shell-store.js",
            "/js/task-registry.js",
            "/js/views/backup-view.js",
            "/js/views/gallery-view.js",
            "/js/views/sync-view.js",
            "/js/views/settings-view.js",
            "/js/components/task-dock.js",
            "/js/components/lightbox.js",
            "/js/components/manual-modal.js",
            "/js/components/scope-tree.js"
        })
        {
            HttpResponseMessage resp = await client.GetAsync(asset, ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task StaticFrontendAssetsAndFallback_ReturnNoCacheAndSupportETag304()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        foreach (string path in new[]
        {
            "/",
            "/app.css",
            "/mobile.css",
            "/js/main.js",
            "/manifest.webmanifest",
            "/sw.js",
            "/spa-fallback-route"
        })
        {
            HttpResponseMessage first = await client.GetAsync(path, ct);
            first.StatusCode.ShouldBe(HttpStatusCode.OK, $"Expected 200 for {path}");
            first.Headers.CacheControl.ShouldNotBeNull($"Expected Cache-Control for {path}");
            first.Headers.CacheControl!.NoCache.ShouldBeTrue($"Expected no-cache for {path}");
            first.Headers.ETag.ShouldNotBeNull($"Expected ETag for {path}");

            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.IfNoneMatch.Add(first.Headers.ETag!);
            HttpResponseMessage second = await client.SendAsync(req, ct);
            second.StatusCode.ShouldBe(HttpStatusCode.NotModified, $"Expected 304 for {path}");
            second.Headers.CacheControl.ShouldNotBeNull();
            second.Headers.CacheControl!.NoCache.ShouldBeTrue();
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

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("en-US")]
    [InlineData("zh-HK")]
    public void LocaleFiles_CoverAllWpfStringResourcesAndWebOverlayWithoutDrift(string locale)
    {
        string repoRoot = FindRepoRoot();
        string xamlPath = Path.Combine(repoRoot, "src", "PicHarbor.Gui", "Resources", $"StringResources.{locale}.xaml");
        string overlayPath = Path.Combine(repoRoot, "src", "PicHarbor.Server", "Locales", $"web-overlay.{locale}.json");
        string generatedPath = Path.Combine(repoRoot, "src", "PicHarbor.Server", "wwwroot", "locales", $"{locale}.json");

        XNamespace xamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace sysNs = "clr-namespace:System;assembly=mscorlib";

        var xamlStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        XDocument xamlDoc = XDocument.Load(xamlPath);
        foreach (XElement elem in xamlDoc.Root!.Elements(sysNs + "String"))
        {
            string key = elem.Attribute(xamlNs + "Key")!.Value;
            xamlStrings.Add(key, elem.Value);
        }

        using JsonDocument overlayDoc = JsonDocument.Parse(File.ReadAllText(overlayPath));
        var overlayKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty prop in overlayDoc.RootElement.EnumerateObject())
        {
            xamlStrings.ContainsKey(prop.Name).ShouldBeFalse(
                $"web-overlay.{locale}.json must not shadow WPF key '{prop.Name}'.");
            overlayKeys.Add(prop.Name);
        }

        using JsonDocument generatedDoc = JsonDocument.Parse(File.ReadAllText(generatedPath));
        var generatedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty prop in generatedDoc.RootElement.EnumerateObject())
        {
            generatedKeys.Add(prop.Name);
            if (xamlStrings.TryGetValue(prop.Name, out string? expectedValue))
            {
                prop.Value.GetString().ShouldBe(expectedValue, $"Mismatch for WPF key '{prop.Name}' in {locale}.json");
            }
        }

        var expectedKeys = new HashSet<string>(xamlStrings.Keys, StringComparer.Ordinal);
        expectedKeys.UnionWith(overlayKeys);
        generatedKeys.ShouldBe(expectedKeys);
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "PicHarbor.sln")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate PicHarbor.sln above test output directory.");
    }

    [Fact]
    public async Task ProtectedApiAndGalleryAssets_RemainAuthGated()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        foreach (string path in new[]
        {
            "/api/auth/session",
            "/api/libraries",
            "/api/libraries/main/stats",
            "/api/devices/iphone",
            "/api/tasks",
            "/api/google-photos/auth/browser-login/status",
            "/api/wireless/status",
            "/api/tools/db-metrics",
            "/gallery-assets/gallery.js"
        })
        {
            HttpResponseMessage resp = await client.GetAsync(path, ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("AUTH_REQUIRED");
        }
    }

    [Fact]
    public async Task WebShell_ExposesPrimaryTabsPermanentScreensAuthOverlayAndSettings()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string html = await (await client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        string apiJs = await (await client.GetAsync("/js/api.js", ct)).Content.ReadAsStringAsync(ct);
        string storeJs = await (await client.GetAsync("/js/shell-store.js", ct)).Content.ReadAsStringAsync(ct);

        // 4 primary tabs mirroring WPF
        html.ShouldContain("data-tab=\"backup\"");
        html.ShouldContain("data-tab=\"gallery\"");
        html.ShouldContain("data-tab=\"sync\"");
        html.ShouldContain("data-tab=\"settings\"");

        // 4 permanently mounted screens + task dock & modal host
        html.ShouldContain("id=\"screen-backup\"");
        html.ShouldContain("id=\"screen-gallery\"");
        html.ShouldContain("id=\"screen-sync\"");
        html.ShouldContain("id=\"screen-settings\"");
        html.ShouldContain("id=\"taskDock\"");
        html.ShouldContain("id=\"modalHost\"");

        // Auth & first-run setup overlay + stop-server topbar button & stopped overlay
        html.ShouldContain("id=\"loginOverlay\"");
        html.ShouldContain("id=\"loginForm\"");
        html.ShouldContain("id=\"setupForm\"");
        html.ShouldContain("id=\"stopServerBtn\"");
        html.ShouldContain("id=\"serverStoppedOverlay\"");
        html.ShouldContain("id=\"serverStoppedReloadBtn\"");
        html.ShouldContain("data-i18n-title=\"ServerBtnStop\"");
        apiJs.ShouldContain("/api/server/stop");

        // 6 Settings sections and core controls
        html.ShouldContain("id=\"settings-sec-backup\"");
        html.ShouldContain("id=\"settings-sec-gallery\"");
        html.ShouldContain("id=\"settings-sec-sync\"");
        html.ShouldContain("id=\"settings-sec-tools\"");
        html.ShouldContain("id=\"settings-sec-security\"");
        html.ShouldContain("id=\"settings-sec-other\"");
        html.ShouldContain("id=\"settings-sec-more\"");
        html.ShouldContain("id=\"settingsRootsBody\"");
        html.ShouldContain("id=\"prefOrganizeScheme\"");
        html.ShouldContain("id=\"prefAutoCompleteLivePair\"");
        html.ShouldContain("id=\"prefGoogleProxy\"");
        html.ShouldNotContain("id=\"prefFtpHost\"");
        html.ShouldContain("id=\"changePasswordForm\"");

        // API & ShellStore hooks
        apiJs.ShouldContain("/api/auth/status");
        apiJs.ShouldContain("/api/settings");
        apiJs.ShouldContain("/api/settings/preferences");
        apiJs.ShouldContain("/api/auth/change-password");
        apiJs.ShouldContain("/pending");
        storeJs.ShouldContain("showTaskBall");
        storeJs.ShouldContain("setTheme");
        storeJs.ShouldContain("updatePreferences");
        storeJs.ShouldContain("loadPending");
    }

    [Fact]
    public async Task GalleryView_BridgesSweetAlbumPendingListLightboxAndH264Compat()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string galleryJs = await (await client.GetAsync("/js/views/gallery-view.js", ct)).Content.ReadAsStringAsync(ct);
        string lightboxJs = await (await client.GetAsync("/js/components/lightbox.js", ct)).Content.ReadAsStringAsync(ct);
        string manualJs = await (await client.GetAsync("/js/components/manual-modal.js", ct)).Content.ReadAsStringAsync(ct);
        string storeJs = await (await client.GetAsync("/js/shell-store.js", ct)).Content.ReadAsStringAsync(ct);

        // Gallery bridges /gallery-assets/sweet-album.js + preserves scroll + subscribes to ShellStore events
        galleryJs.ShouldContain("/gallery-assets/sweet-album.js");
        galleryJs.ShouldContain("/gallery-assets/sweet-album.css");
        galleryJs.ShouldContain("store.on(\"nav\"");
        galleryJs.ShouldContain("store.on(\"root\"");
        galleryJs.ShouldContain("store.on(\"lang\"");
        galleryJs.ShouldContain("store.on(\"pending\"");
        galleryJs.ShouldContain("savedGridScroll");

        // Lightbox supports HEVC -> ?compat=h264 fallback, Live Photo playback, filmstrip, and properties panel
        lightboxJs.ShouldContain("compat=h264");
        lightboxJs.ShouldContain("hvc1");
        lightboxJs.ShouldContain("lb-filmstrip");
        lightboxJs.ShouldContain("lb-props");
        lightboxJs.ShouldContain("liveVideo");

        // Unified pending modal wired to ShellStore persistence
        manualJs.ShouldContain("store.removePending");
        manualJs.ShouldContain("store.clearPending");

        // Task ball strictly hidden on gallery tab
        storeJs.ShouldContain("this.tab !== \"gallery\"");
    }

    [Fact]
    public async Task BackupViewAndTaskDock_ExposeHeroStatsPollingAndTaskCenter()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string html = await (await client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        string apiJs = await (await client.GetAsync("/js/api.js", ct)).Content.ReadAsStringAsync(ct);
        string backupJs = await (await client.GetAsync("/js/views/backup-view.js", ct)).Content.ReadAsStringAsync(ct);
        string registryJs = await (await client.GetAsync("/js/task-registry.js", ct)).Content.ReadAsStringAsync(ct);
        string dockJs = await (await client.GetAsync("/js/components/task-dock.js", ct)).Content.ReadAsStringAsync(ct);

        // Backup screen mount slots & 3-segment device switcher
        html.ShouldContain("id=\"backupHeroSlot\"");
        html.ShouldContain("id=\"backupCanvas\"");
        html.ShouldContain("data-device-mode=\"iphone\"");
        html.ShouldContain("data-device-mode=\"android\"");
        html.ShouldContain("data-device-mode=\"pairing\"");

        // Round 3 API hooks
        apiJs.ShouldContain("/api/devices/iphone");
        apiJs.ShouldContain("/api/android/discover");
        apiJs.ShouldContain("/api/android/albums");
        apiJs.ShouldContain("/stats");
        apiJs.ShouldContain("/items");

        // Backup view subscribes to ShellStore events, polls iPhone, loads stats, and starts tasks
        backupJs.ShouldContain("store.on(\"root\"");
        backupJs.ShouldContain("store.on(\"nav\"");
        backupJs.ShouldContain("store.on(\"lang\"");
        backupJs.ShouldContain("deviceApi.probeIPhone");
        backupJs.ShouldContain("deviceApi.discoverAndroid");
        backupJs.ShouldContain("deviceApi.listAndroidAlbums");
        backupJs.ShouldContain("libraryApi.stats");
        backupJs.ShouldContain("taskApi.startIPhoneBackup");
        backupJs.ShouldContain("taskApi.startAndroidBackup");

        // Task registry & dock: WS progress, auto-expand, pause/resume/cancel/dismiss, detail modal, gallery hide
        registryJs.ShouldContain("/api/ws/progress");
        registryJs.ShouldContain("store.setHasVisibleTaskCard");
        registryJs.ShouldContain("just-started");
        registryJs.ShouldContain("dismiss(");
        dockJs.ShouldContain("showTaskBall");
        dockJs.ShouldContain("store.openModal");
        dockJs.ShouldContain("store.closeModal");
        dockJs.ShouldContain("taskApi.pause");
        dockJs.ShouldContain("taskApi.resume");
        dockJs.ShouldContain("taskApi.cancel");
        dockJs.ShouldContain("taskApi.items");
    }

    [Fact]
    public async Task SyncViewWirelessAndTools_ExposeRound4BrowserLoginRestoreAndMaintenanceHooks()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string apiJs = await (await client.GetAsync("/js/api.js", ct)).Content.ReadAsStringAsync(ct);
        string syncJs = await (await client.GetAsync("/js/views/sync-view.js", ct)).Content.ReadAsStringAsync(ct);
        string backupJs = await (await client.GetAsync("/js/views/backup-view.js", ct)).Content.ReadAsStringAsync(ct);
        string settingsJs = await (await client.GetAsync("/js/views/settings-view.js", ct)).Content.ReadAsStringAsync(ct);
        string dockJs = await (await client.GetAsync("/js/components/task-dock.js", ct)).Content.ReadAsStringAsync(ct);

        // Round 4 API endpoints
        apiJs.ShouldContain("/api/google-photos/auth/browser-login");
        apiJs.ShouldContain("/api/google-photos/auth/browser-login/status");
        apiJs.ShouldContain("/api/google-photos/auth/browser-login/cancel");
        apiJs.ShouldContain("/api/tasks/iphone-sync");
        apiJs.ShouldContain("/api/tasks/android-sync");
        apiJs.ShouldContain("/api/wireless/status");
        apiJs.ShouldContain("/api/tools/db-metrics");
        apiJs.ShouldContain("/api/tools/reorganize/preview");
        apiJs.ShouldContain("/api/tools/maintenance/check");

        // Sync view: Google browser login + fallback, failed retry, iPhone/Android restore, ShellStore subscriptions
        syncJs.ShouldContain("googleApi.startBrowserLogin");
        syncJs.ShouldContain("googleApi.cancelBrowserLogin");
        syncJs.ShouldContain("googleApi.login");
        syncJs.ShouldContain("taskApi.startGooglePhotosSync");
        syncJs.ShouldContain("taskApi.startIPhoneSync");
        syncJs.ShouldContain("taskApi.startAndroidSync");
        syncJs.ShouldContain("openManualModal");
        syncJs.ShouldContain("store.on(\"root\"");
        syncJs.ShouldContain("store.on(\"pending\"");
        syncJs.ShouldContain("store.on(\"lang\"");

        // Wireless pairing in backup view & built-in tools in settings view
        backupJs.ShouldContain("wirelessApi.start");
        backupJs.ShouldContain("wirelessApi.stop");
        backupJs.ShouldContain("wirelessApi.refreshCode");
        settingsJs.ShouldContain("toolsApi.reorganizePreview");
        settingsJs.ShouldContain("taskApi.startLibraryCheck");
        settingsJs.ShouldContain("taskApi.startExifSync");
        settingsJs.ShouldContain("taskApi.startDbRepair");
        settingsJs.ShouldContain("toolsApi.dbMetrics");

        // Task dock supports iPhoneSync, AndroidSync, and failed retry
        dockJs.ShouldContain("IPhoneSync");
        dockJs.ShouldContain("AndroidSync");
        dockJs.ShouldContain("BtnRetryFailed");
    }

    [Fact]
    public async Task SpaFallback_ReturnsIndexHtmlForUnmatchedUiRoutesWithoutShadowingApi404()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        HttpResponseMessage spaResp = await client.GetAsync("/gallery/albums", ct);
        spaResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        spaResp.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        string html = await spaResp.Content.ReadAsStringAsync(ct);
        html.ShouldContain("<title>PicHarbor</title>");
        html.ShouldContain("id=\"loginOverlay\"");

        // Unknown /api/* routes remain auth-gated when unauthenticated and 404 when authenticated
        HttpResponseMessage unauthApi = await client.GetAsync("/api/does-not-exist", ct);
        unauthApi.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage missingApi = await client.GetAsync("/api/does-not-exist", ct);
        missingApi.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task HamburgerButtonHiddenAbove768px_AndServerUpdateMergedIntoAboutWithOtherBadge()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        string html = await (await client.GetAsync("/", ct)).Content.ReadAsStringAsync(ct);
        string css = await (await client.GetAsync("/app.css", ct)).Content.ReadAsStringAsync(ct);
        string updateCardJs = await (await client.GetAsync("/js/components/server-update-card.js", ct)).Content.ReadAsStringAsync(ct);
        string pwaJs = await (await client.GetAsync("/js/components/pwa-install.js", ct)).Content.ReadAsStringAsync(ct);

        // PWA install banner re-renders its texts on locale change instead of
        // staying in the language it first rendered with.
        pwaJs.ShouldContain("onLocaleChange(refreshBannerTexts)");
        pwaJs.ShouldContain("renderBanner(\"PwaInstallBannerText\"");
        // Settings About offers a permanent install entry in the card header alongside Re-run Wizard,
        // without persistent hint text on the page.
        pwaJs.ShouldContain("export async function promptPwaInstall()");
        pwaJs.ShouldContain("export function getPwaInstallState()");
        html.ShouldContain("id=\"aboutInstallAppBtn\"");
        html.ShouldNotContain("id=\"aboutInstallAppStatus\"");

        // Topbar logo uses the app icon asset
        html.ShouldContain("class=\"tb-logo-img\" src=\"/icons/pwa-192.png\"");

        // Topbar right icon buttons in exact visual order (left-to-right: lang, theme, stop, logout, lock)
        // all using unified 24x24 outline icons
        int tbRightStart = html.IndexOf("class=\"tb-right\"", StringComparison.Ordinal);
        int tbRightEnd = html.IndexOf("</header>", tbRightStart, StringComparison.Ordinal);
        tbRightStart.ShouldBeGreaterThan(0);
        string tbRight = html[tbRightStart..tbRightEnd];
        int langIdx = tbRight.IndexOf("id=\"langToggleBtn\"", StringComparison.Ordinal);
        int themeIdx = tbRight.IndexOf("id=\"themeToggleBtn\"", StringComparison.Ordinal);
        int stopIdx = tbRight.IndexOf("id=\"stopServerBtn\"", StringComparison.Ordinal);
        int logoutIdx = tbRight.IndexOf("id=\"logoutBtn\"", StringComparison.Ordinal);
        int lockIdx = tbRight.IndexOf("id=\"vaultLockBtn\"", StringComparison.Ordinal);
        langIdx.ShouldBeGreaterThan(0);
        themeIdx.ShouldBeGreaterThan(langIdx);
        stopIdx.ShouldBeGreaterThan(themeIdx);
        logoutIdx.ShouldBeGreaterThan(stopIdx);
        lockIdx.ShouldBeGreaterThan(logoutIdx);
        tbRight.ShouldContain("#pcl-tb-lang");
        tbRight.ShouldContain("#pcl-tb-theme-system");
        tbRight.ShouldContain("#pcl-power");
        tbRight.ShouldContain("#pcl-logout");
        tbRight.ShouldContain("#pcl-tb-lock");

        string mainJs = await (await client.GetAsync("/js/main.js", ct)).Content.ReadAsStringAsync(ct);
        mainJs.ShouldContain("pcl-tb-theme-light");
        mainJs.ShouldContain("pcl-tb-theme-dark");
        mainJs.ShouldContain("pcl-tb-theme-system");

        // Vault unlock transition reloads settings so backup-location inaccessible warning clears automatically
        string settingsViewJs = await (await client.GetAsync("/js/views/settings-view.js", ct)).Content.ReadAsStringAsync(ct);
        int vaultSubIdx = settingsViewJs.IndexOf("onVaultStatusChange(", StringComparison.Ordinal);
        vaultSubIdx.ShouldBeGreaterThan(0);
        string vaultSubBlock = settingsViewJs[vaultSubIdx..Math.Min(settingsViewJs.Length, vaultSubIdx + 450)];
        vaultSubBlock.ShouldContain("store.loadSettings()");

        // Hamburger button hidden by default with higher specificity than .tb-ctrl, and only revealed at <=768px
        css.ShouldContain(".tb-ctrl.sidebar-toggle-btn");
        int media820Idx = css.IndexOf("@media (max-width: 820px)", StringComparison.Ordinal);
        int media768Idx = css.IndexOf("@media (max-width: 768px)", StringComparison.Ordinal);
        media820Idx.ShouldBeGreaterThan(0);
        media768Idx.ShouldBeGreaterThan(media820Idx);
        string between820And768 = css[media820Idx..media768Idx];
        between820And768.ShouldNotContain(".sidebar-toggle-btn");
        string after768 = css[media768Idx..];
        after768.ShouldContain(".sidebar-toggle-btn");
        after768.ShouldContain("display: inline-flex !important");

        // Server update container lives inside settings-sec-other (below port/bind info) and NOT inside settings-sec-more;
        // duplicate legacy version/latest rows and check button are removed while rerun-wizard button remains.
        int otherIdx = html.IndexOf("id=\"settings-sec-other\"", StringComparison.Ordinal);
        int serverIdx = html.IndexOf("id=\"settings-sec-server\"", StringComparison.Ordinal);
        int moreIdx = html.IndexOf("id=\"settings-sec-more\"", StringComparison.Ordinal);
        otherIdx.ShouldBeGreaterThan(0);
        serverIdx.ShouldBeGreaterThan(otherIdx);
        moreIdx.ShouldBeGreaterThan(serverIdx);

        string otherSection = html[otherIdx..serverIdx];
        string moreSection = html[moreIdx..];
        otherSection.ShouldContain("id=\"aboutInstallAppBtn\"");
        otherSection.ShouldContain("id=\"aboutRerunWizardBtn\"");
        otherSection.IndexOf("id=\"aboutInstallAppBtn\"", StringComparison.Ordinal)
            .ShouldBeLessThan(otherSection.IndexOf("id=\"aboutBindMode\"", StringComparison.Ordinal));
        otherSection.ShouldNotContain("id=\"aboutCheckLatestBtn\"");
        otherSection.ShouldNotContain("id=\"aboutVersion\"");
        otherSection.ShouldNotContain("id=\"aboutLatestStatus\"");
        otherSection.ShouldContain("id=\"aboutBindMode\"");
        otherSection.ShouldContain("id=\"aboutPort\"");
        otherSection.ShouldContain("id=\"settingsServerUpdateCard\"");
        otherSection.IndexOf("id=\"settingsServerUpdateCard\"", StringComparison.Ordinal)
            .ShouldBeGreaterThan(otherSection.IndexOf("id=\"aboutPort\"", StringComparison.Ordinal));
        moreSection.ShouldNotContain("id=\"settingsServerUpdateCard\"");

        // Update badge attaches to topbar settings tab + sidebar "other" entry (not "more")
        updateCardJs.ShouldContain(".nav-tab[data-tab=\"settings\"]");
        updateCardJs.ShouldContain("[data-settings-sub=\"other\"]");
        updateCardJs.ShouldNotContain("[data-settings-sub=\"more\"]");

        // Network & Listening card is placed first in Settings -> Server panel (above Unlock Duration)
        string serverPanelJs = await (await client.GetAsync("/js/views/server-settings-panel.js", ct)).Content.ReadAsStringAsync(ct);
        string apiJs = await (await client.GetAsync("/js/api.js", ct)).Content.ReadAsStringAsync(ct);
        int netCardIdx = serverPanelJs.IndexOf("srvNetworkCard", StringComparison.Ordinal);
        int unlockCardIdx = serverPanelJs.IndexOf("ServerCardUnlockDuration", StringComparison.Ordinal);
        netCardIdx.ShouldBeGreaterThan(0);
        unlockCardIdx.ShouldBeGreaterThan(netCardIdx);
        serverPanelJs.ShouldContain("srvNetworkPort");
        serverPanelJs.ShouldContain("srvNetworkBindMode");
        serverPanelJs.ShouldContain("srvNetworkSaveRestartBtn");
        serverPanelJs.ShouldContain("srvNetworkNewUrlLink");
        serverPanelJs.ShouldContain("ServerNetworkLanHint");
        apiJs.ShouldContain("/api/server/network");
    }
}
