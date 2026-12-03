using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.Server.Runtime;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ServerInstanceMenuTests
{
    private static PidRecord SampleRecord() => new(
        Pid: 4242,
        Url: "http://127.0.0.1:18492",
        StartedAtUtc: DateTimeOffset.UtcNow,
        Version: "2.8.0",
        Port: 18492,
        BindMode: "local",
        DataDir: @"C:\Temp\ph-data",
        SilentMode: true,
        ExecutablePath: @"C:\App\PicHarbor.Server.exe",
        LaunchArgs: ["--silent", "--port", "18492", "--data-dir", @"C:\Temp\ph-data"]);

    [Fact]
    public void LaunchModeDecisionChain_CliOverridesSetting_DefaultIsApp_FallbacksToBrowserWhenMissing()
    {
        // 1. Default (persisted null) => app when runtime + shell available
        LaunchModeDecision dDefault = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse([]),
            persistedLaunchMode: null,
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dDefault.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeApp);
        dDefault.FellBackToBrowser.ShouldBeFalse();

        // 2. CLI --browser overrides persisted "app"
        LaunchModeDecision dCliBrowser = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse(["--browser"]),
            persistedLaunchMode: "app",
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dCliBrowser.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeBrowser);

        // 3. CLI --app overrides persisted "none"
        LaunchModeDecision dCliApp = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse(["--app"]),
            persistedLaunchMode: "none",
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dCliApp.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeApp);

        // 4. CLI --no-browser overrides persisted "app"
        LaunchModeDecision dCliNone = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse(["--no-browser"]),
            persistedLaunchMode: "app",
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dCliNone.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeNone);

        // 5. WebView runtime missing => fallback to browser with reason
        LaunchModeDecision dNoRuntime = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse([]),
            persistedLaunchMode: "app",
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => false);
        dNoRuntime.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeBrowser);
        dNoRuntime.FellBackToBrowser.ShouldBeTrue();
        dNoRuntime.FallbackReason.ShouldBe("WEBVIEW_RUNTIME_MISSING");

        // 6. App shell binary missing => fallback to browser with reason
        LaunchModeDecision dNoShell = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse([]),
            persistedLaunchMode: "app",
            isHeaded: true,
            findAppShell: () => null,
            isWebViewRuntimeAvailable: () => true);
        dNoShell.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeBrowser);
        dNoShell.FellBackToBrowser.ShouldBeTrue();
        dNoShell.FallbackReason.ShouldBe("APP_SHELL_MISSING");

        // 7. Headless session => none even with --app
        LaunchModeDecision dHeadless = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse(["--app"]),
            persistedLaunchMode: "app",
            isHeaded: false,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dHeadless.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeNone);
        dHeadless.FallbackReason.ShouldBe("HEADLESS");

        // 8. Autostart => always none
        LaunchModeDecision dAutostart = ServerLaunchManager.ResolveLaunchMode(
            ServerCliOptions.Parse(["--autostart"]),
            persistedLaunchMode: "app",
            isHeaded: true,
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);
        dAutostart.EffectiveMode.ShouldBe(ServerLaunchManager.LaunchModeNone);
        dAutostart.FallbackReason.ShouldBe("AUTOSTART");
    }

    [Fact]
    public void SecondInstance_HeadedOpensSilentlyWithNoMenuOrOutput()
    {
        string? openedAppUrl = null;
        var output = new StringWriter();
        int code = ServerLaunchManager.HandleSecondInstance(
            SampleRecord(),
            @"C:\Temp\ph-data",
            ServerCliOptions.Parse([]),
            persistedLaunchMode: "app",
            isHeaded: true,
            output: output,
            openAppWindow: (_, url, _, _, _, _) => { openedAppUrl = url; return true; },
            findAppShell: () => @"C:\fake\PicHarbor.WebView2LoginHost.exe",
            isWebViewRuntimeAvailable: () => true);

        code.ShouldBe(0);
        openedAppUrl.ShouldBe("http://127.0.0.1:18492");
        output.ToString().ShouldBeEmpty();
    }

    [Fact]
    public void SecondInstance_HeadlessOrOpenFailure_PrintsSingleFallbackUrlLine()
    {
        // Headless prints one line with URL
        var headlessOut = new StringWriter();
        int codeHeadless = ServerLaunchManager.HandleSecondInstance(
            SampleRecord(),
            @"C:\Temp\ph-data",
            ServerCliOptions.Parse([]),
            persistedLaunchMode: "app",
            isHeaded: false,
            output: headlessOut);
        codeHeadless.ShouldBe(0);
        headlessOut.ToString().Trim().ShouldBe("PicHarbor Server: http://127.0.0.1:18492");

        // Headed open failure prints one fallback line with URL
        var failOut = new StringWriter();
        int codeFail = ServerLaunchManager.HandleSecondInstance(
            SampleRecord(),
            @"C:\Temp\ph-data",
            ServerCliOptions.Parse(["--browser"]),
            persistedLaunchMode: "browser",
            isHeaded: true,
            output: failOut,
            openBrowser: _ => false);
        codeFail.ShouldBe(0);
        failOut.ToString().Trim().ShouldBe("PicHarbor Server: http://127.0.0.1:18492");
    }

    [Fact]
    public void CliOptions_ParsesRestartAndBuildsPreservedLaunchArgs()
    {
        ServerCliOptions cli = ServerCliOptions.Parse(["--restart", "--data-dir", @"C:\Temp\ph-data"]);
        cli.RestartRequested.ShouldBeTrue();
        cli.DataDirOverride.ShouldBe(@"C:\Temp\ph-data");

        IReadOnlyList<string> args = ServerLaunchManager.BuildRestartLaunchArgs(SampleRecord(), @"C:\Temp\ph-data");
        args.ShouldContain("--port");
        args.ShouldContain("18492");
        args.ShouldContain("--data-dir");
        args.ShouldContain(@"C:\Temp\ph-data");
        args.ShouldContain("--silent");
        args.ShouldContain("--daemon-child");
        args.ShouldNotContain("--restart");
        args.ShouldNotContain("--autostart");
    }

    [Fact]
    public async Task ServerEndpoints_LaunchModePersistence_OneTimeHints_AndRestartEndpoint()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var shutdownTriggered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.RemoveAll<ServerUpdateEnvironment>();
                services.AddSingleton(new ServerUpdateEnvironment(
                    StartupArgs: ["--browser"],
                    ShutdownTrigger: () => shutdownTriggered.TrySetResult(true)));
            });

        using HttpClient client = host.CreateClient(out _);

        // Unauthenticated POST /api/server/restart must be rejected
        HttpResponseMessage unauthRestart = await client.PostAsync("/api/server/restart", null, ct);
        unauthRestart.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // GET /api/server/settings defaults launchMode to "app", exposes cliLaunchModeOverride without overwriting saved setting
        JsonObject s1 = JsonNode.Parse(await (await client.GetAsync("/api/server/settings", ct)).Content.ReadAsStringAsync(ct))!.AsObject();
        s1["launchMode"]!.GetValue<string>().ShouldBe("app");
        s1["cliLaunchModeOverride"]!.GetValue<string>().ShouldBe("browser");
        s1["appWindowHintShown"]!.GetValue<bool>().ShouldBeFalse();
        s1["appWindowFallbackHintShown"]!.GetValue<bool>().ShouldBeFalse();

        // PUT /api/server/settings persists launchMode
        HttpResponseMessage putResp = await client.PutAsJsonAsync("/api/server/settings", new { launchMode = "none" }, ct);
        putResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject putJson = JsonNode.Parse(await putResp.Content.ReadAsStringAsync(ct))!.AsObject();
        putJson["launchMode"]!.GetValue<string>().ShouldBe("none");

        // POST /api/server/launch-hint/ack persists one-time hint flags
        HttpResponseMessage ackApp = await client.PostAsJsonAsync("/api/server/launch-hint/ack", new { kind = "app" }, ct);
        ackApp.StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage ackFallback = await client.PostAsJsonAsync("/api/server/launch-hint/ack", new { kind = "fallback" }, ct);
        ackFallback.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonObject s2 = JsonNode.Parse(await (await client.GetAsync("/api/server/settings", ct)).Content.ReadAsStringAsync(ct))!.AsObject();
        s2["launchMode"]!.GetValue<string>().ShouldBe("none");
        s2["appWindowHintShown"]!.GetValue<bool>().ShouldBeTrue();
        s2["appWindowFallbackHintShown"]!.GetValue<bool>().ShouldBeTrue();

        // Authenticated POST /api/server/restart triggers restart
        HttpResponseMessage restartResp = await client.PostAsync("/api/server/restart", null, ct);
        restartResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject restartJson = JsonNode.Parse(await restartResp.Content.ReadAsStringAsync(ct))!.AsObject();
        restartJson["ok"]!.GetValue<bool>().ShouldBeTrue();
        restartJson["restarting"]!.GetValue<bool>().ShouldBeTrue();

        bool triggered = await shutdownTriggered.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
        triggered.ShouldBeTrue();
    }

    [Fact]
    public void WebFrontendAssets_WireRestartButton_LaunchModeSelector_AndAppWindowUaPwaHiding()
    {
        string repoRoot = FindRepoRoot();
        string wwwroot = Path.Combine(repoRoot, "src", "PicHarbor.Server", "wwwroot");

        string indexHtml = File.ReadAllText(Path.Combine(wwwroot, "index.html"));
        indexHtml.ShouldContain("id=\"restartServerBtn\"");
        indexHtml.ShouldContain("#pcl-restart");
        // Restart button must not use red danger hover class
        indexHtml.ShouldContain("class=\"tb-ctrl tb-ctrl-icon\" id=\"restartServerBtn\"");

        string svg = File.ReadAllText(Path.Combine(wwwroot, "icons", "pcl-icons.svg"));
        svg.ShouldContain("id=\"pcl-restart\"");

        string pwaJs = File.ReadAllText(Path.Combine(wwwroot, "js", "components", "pwa-install.js"));
        pwaJs.ShouldContain("PicHarborApp");
        pwaJs.ShouldContain("isAppWindowClient");

        string settingsJs = File.ReadAllText(Path.Combine(wwwroot, "js", "views", "settings-view.js"));
        settingsJs.ShouldContain("isAppWindowClient");

        string panelJs = File.ReadAllText(Path.Combine(wwwroot, "js", "views", "server-settings-panel.js"));
        panelJs.ShouldContain("srvLaunchModeSelect");
        panelJs.ShouldContain("ServerCardLaunchMode");

        string mainJs = File.ReadAllText(Path.Combine(wwwroot, "js", "main.js"));
        mainJs.ShouldContain("openRestartServerConfirmModal");
        mainJs.ShouldContain("checkOneTimeLaunchHint");
        mainJs.ShouldContain("pollServerReconnect");

        foreach (string lang in new[] { "zh-CN", "en-US", "zh-HK" })
        {
            string loc = File.ReadAllText(Path.Combine(wwwroot, "locales", $"{lang}.json"));
            loc.ShouldContain("ServerBtnRestart");
            loc.ShouldContain("ServerCardLaunchMode");
            loc.ShouldContain("AppWindowFirstHintBody");
            loc.ShouldContain("AppWindowFallbackHintBody");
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
}
