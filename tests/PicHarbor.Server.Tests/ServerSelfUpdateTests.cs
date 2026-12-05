using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ServerSelfUpdateTests : IDisposable
{
    private readonly string tempDir;

    public ServerSelfUpdateTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-selfupdate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private (ServerOptions Options, ServerSettingsStore Store) CreateSettingsStore()
    {
        var opts = new ServerOptions { DataDir = tempDir, Port = 18499 };
        return (opts, new ServerSettingsStore(opts));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public async Task CheckAsync_WhenReleasesHaveNoServerAssets_ReportsUpToDateNotPublished()
    {
        var (opts, store) = CreateSettingsStore();
        string json = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v2.7.1",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.7.1",
                assets = new[]
                {
                    new
                    {
                        name = "PicHarbor.Gui.exe",
                        size = 50_000_000L,
                        browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.7.1/PicHarbor.Gui.exe"
                    }
                }
            }
        });

        var svc = new ServerSelfUpdateService(opts, store, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.0",
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })));

        ServerUpdateStatusDto status = await svc.CheckAsync(isAuto: false, CancellationToken.None);

        Assert.Equal("up_to_date", status.Status);
        Assert.False(status.ServerPublished);
        Assert.False(status.HasUpdate);
        Assert.False(status.ShowBadge);
        Assert.Null(status.LatestVersion);
        Assert.Null(status.AssetDownloadUrl);
    }

    [Fact]
    public async Task CheckAsync_WalksBackwardsPastWpfOnlyRelease_AndRejectsForeignDownloadUrl()
    {
        var (opts, store) = CreateSettingsStore();
        string json = JsonSerializer.Serialize(new object[]
        {
            // Latest tag has a forged foreign URL -> must be rejected
            new
            {
                tag_name = "v2.9.0",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.9.0",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = 1000L, browser_download_url = "https://evil.example.com/PicHarbor.Server-win-x64.exe" },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = 90L, browser_download_url = "https://evil.example.com/PicHarbor.Server-win-x64.exe.sha256" }
                }
            },
            // Previous official release has valid Server assets
            new
            {
                tag_name = "v2.8.0",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = 2048L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe" },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = 95L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe.sha256" }
                }
            }
        });

        var svc = new ServerSelfUpdateService(opts, store, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.1",
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            })));

        ServerUpdateStatusDto status = await svc.CheckAsync(isAuto: false, CancellationToken.None);

        Assert.Equal("update_available", status.Status);
        Assert.True(status.ServerPublished);
        Assert.True(status.HasUpdate);
        Assert.True(status.ShowBadge);
        Assert.Equal("2.8.0", status.LatestVersion);
        Assert.Equal("https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe", status.AssetDownloadUrl);
    }

    [Fact]
    public async Task EndToEnd_SimulatedRelease_DownloadVerifyReplaceRestart_AndBakRollback()
    {
        var (opts, store) = CreateSettingsStore();
        string fakeExe = Path.Combine(tempDir, "PicHarbor.Server.exe");
        byte[] oldBytes = Encoding.UTF8.GetBytes("OLD_SERVER_BINARY_V2_7_1");
        byte[] newBytes = Encoding.UTF8.GetBytes("NEW_SERVER_BINARY_V2_8_0_VALIDATED");
        await File.WriteAllBytesAsync(fakeExe, oldBytes, TestContext.Current.CancellationToken);

        string newHash = Convert.ToHexString(SHA256.HashData(newBytes)).ToLowerInvariant();
        string shaContent = $"{newHash}  PicHarbor.Server-win-x64.exe\n";

        string exeUrl = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe";
        string shaUrl = exeUrl + ".sha256";
        string releasesJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v2.8.0",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = (long)newBytes.Length, browser_download_url = exeUrl },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = (long)shaContent.Length, browser_download_url = shaUrl }
                }
            }
        });

        string? launchedExe = null;
        IReadOnlyList<string>? launchedArgs = null;
        bool shutdownTriggered = false;

        var svc = new ServerSelfUpdateService(opts, store, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.1",
            ExecutablePathOverride: fakeExe,
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            StartupArgs: ["--silent", "--port", "18499", "--data-dir", tempDir],
            ProcessStarter: (exe, args) => { launchedExe = exe; launchedArgs = args; },
            ShutdownTrigger: () => { shutdownTriggered = true; },
            MessageHandlerFactory: () => new StubHttpHandler(req =>
            {
                string u = req.RequestUri!.ToString();
                if (u == exeUrl)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newBytes) };
                if (u == shaUrl)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(shaContent, Encoding.UTF8) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") };
            })));

        // 1. Check
        ServerUpdateStatusDto checkedStatus = await svc.CheckAsync(isAuto: false, CancellationToken.None);
        Assert.True(checkedStatus.HasUpdate);
        Assert.True(checkedStatus.ShowBadge);
        Assert.Equal(exeUrl, checkedStatus.AssetDownloadUrl);

        // 2. Skip hides badge; clear restores badge
        ServerUpdateStatusDto skipped = svc.SkipVersion("2.8.0");
        Assert.True(skipped.IsSkipped);
        Assert.False(skipped.ShowBadge);
        Assert.True(svc.SkipVersion(null).ShowBadge);

        // 3. Download & Verify
        ServerUpdateStatusDto ready = await svc.DownloadAndVerifySynchronousForTestAsync(CancellationToken.None);
        Assert.Equal("ready", ready.DownloadState);
        Assert.Equal(100, ready.DownloadPercent);
        Assert.Equal("2.8.0", ready.StagedVersion);

        // 4. Confirm restart & replace
        var (ok, errCode, _, afterInstall) = svc.ApplyAndRestart();
        Assert.True(ok, errCode);
        Assert.Equal("restarting", afterInstall.DownloadState);
        Assert.True(shutdownTriggered);
        Assert.Equal(fakeExe, launchedExe);
        Assert.NotNull(launchedArgs);
        Assert.Contains("--silent", launchedArgs!);
        Assert.Contains("18499", launchedArgs!);
        Assert.Contains(tempDir, launchedArgs!);
        Assert.Contains("--updated-from", launchedArgs!);
        Assert.Contains("2.7.1", launchedArgs!);

        // 5. Verify new binary in place and .bak preserves old binary for rollback
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(fakeExe, TestContext.Current.CancellationToken));
        string bakPath = fakeExe + ".bak";
        Assert.True(File.Exists(bakPath));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(bakPath, TestContext.Current.CancellationToken));

        // 6. Simulate rollback from .bak
        File.Copy(bakPath, fakeExe, overwrite: true);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(fakeExe, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_Sha256Mismatch_PreservesOldBinaryAndReportsError()
    {
        var (opts, store) = CreateSettingsStore();
        string fakeExe = Path.Combine(tempDir, "PicHarbor.Server.exe");
        byte[] oldBytes = Encoding.UTF8.GetBytes("OLD_BINARY");
        byte[] newBytes = Encoding.UTF8.GetBytes("CORRUPT_NEW_BINARY");
        await File.WriteAllBytesAsync(fakeExe, oldBytes, TestContext.Current.CancellationToken);

        string exeUrl = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe";
        string shaUrl = exeUrl + ".sha256";
        string wrongSha = new string('0', 64) + "  PicHarbor.Server-win-x64.exe\n";
        string releasesJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v2.8.0",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = (long)newBytes.Length, browser_download_url = exeUrl },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = (long)wrongSha.Length, browser_download_url = shaUrl }
                }
            }
        });

        var svc = new ServerSelfUpdateService(opts, store, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.1",
            ExecutablePathOverride: fakeExe,
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(req =>
            {
                string u = req.RequestUri!.ToString();
                if (u == exeUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newBytes) };
                if (u == shaUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(wrongSha, Encoding.UTF8) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson, Encoding.UTF8, "application/json") };
            })));

        ServerUpdateStatusDto failed = await svc.DownloadAndVerifySynchronousForTestAsync(CancellationToken.None);
        Assert.Equal("error", failed.DownloadState);
        Assert.Contains("SHA-256", failed.Error ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(fakeExe, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DevBuild_RejectsInstall_AndRateLimitDoesNotRetryStorm()
    {
        var (opts, store) = CreateSettingsStore();
        int httpCalls = 0;

        var svc = new ServerSelfUpdateService(opts, store, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.1",
            IsPackagedOverride: false,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ =>
            {
                httpCalls++;
                return new HttpResponseMessage((HttpStatusCode)429);
            })));

        ServerUpdateStatusDto autoStatus = await svc.CheckAsync(isAuto: true, CancellationToken.None);
        Assert.True(autoStatus.RateLimited);
        Assert.Null(autoStatus.Error); // Auto-check fails silently
        Assert.Equal(1, httpCalls);

        ServerUpdateStatusDto manualStatus = await svc.CheckAsync(isAuto: false, CancellationToken.None);
        Assert.True(manualStatus.RateLimited);
        Assert.NotNull(manualStatus.Error); // Manual check surfaces error
        Assert.Equal(2, httpCalls);

        var (ok, errCode, _, _) = svc.ApplyAndRestart();
        Assert.False(ok);
        Assert.Equal("UPDATE_DEV_BUILD_UNSUPPORTED", errCode);
    }

    [Fact]
    public void ServerSemVer_OrdersPrereleaseAndStableCorrectly()
    {
        string[] ordered = ["2.8.0-alpha1", "2.8.0-alpha2", "2.8.0-alpha10", "2.8.0-beta1", "2.8.0-rc1", "2.8.0", "2.8.1-alpha1"];
        for (int i = 0; i < ordered.Length - 1; i++)
        {
            ServerSemVer a = ServerSemVer.TryParse(ordered[i])!;
            ServerSemVer b = ServerSemVer.TryParse(ordered[i + 1])!;
            Assert.True(a.CompareTo(b) < 0, $"Expected {ordered[i]} < {ordered[i + 1]}");
            Assert.True(b.CompareTo(a) > 0, $"Expected {ordered[i + 1]} > {ordered[i]}");
        }

        ServerSemVer withMeta = ServerSemVer.TryParse("v2.8.0-alpha1+g1234567")!;
        ServerSemVer plain = ServerSemVer.TryParse("2.8.0-alpha1")!;
        Assert.Equal(0, withMeta.CompareTo(plain));
        Assert.True(withMeta.IsPrerelease);
        Assert.Equal("2.8.0-alpha1", withMeta.Normalized);
    }

    [Fact]
    public async Task PrereleaseChannel_AlphaReceivesAlpha2AndStable_WhileStableIgnoresPrerelease()
    {
        string prereleaseOnlyJson = JsonSerializer.Serialize(new[]
        {
            new
            {
                tag_name = "v2.8.0-alpha2",
                draft = false,
                prerelease = true,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0-alpha2",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = 4096L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-alpha2/PicHarbor.Server-win-x64.exe" },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = 95L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-alpha2/PicHarbor.Server-win-x64.exe.sha256" }
                }
            }
        });

        // 1. Stable user (2.7.1) ignores prerelease v2.8.0-alpha2
        var (opts1, store1) = CreateSettingsStore();
        var stableSvc = new ServerSelfUpdateService(opts1, store1, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.7.1",
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(prereleaseOnlyJson, Encoding.UTF8, "application/json")
            })));
        ServerUpdateStatusDto stableCheck = await stableSvc.CheckAsync(isAuto: false, TestContext.Current.CancellationToken);
        Assert.Equal("up_to_date", stableCheck.Status);
        Assert.False(stableCheck.HasUpdate);
        Assert.False(stableCheck.ServerPublished);

        // 2. Alpha1 user (2.8.0-alpha1) receives v2.8.0-alpha2
        var (opts2, store2) = CreateSettingsStore();
        var alpha1Svc = new ServerSelfUpdateService(opts2, store2, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.8.0-alpha1",
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(prereleaseOnlyJson, Encoding.UTF8, "application/json")
            })));
        ServerUpdateStatusDto alpha1Check = await alpha1Svc.CheckAsync(isAuto: false, TestContext.Current.CancellationToken);
        Assert.Equal("update_available", alpha1Check.Status);
        Assert.True(alpha1Check.HasUpdate);
        Assert.True(alpha1Check.ShowBadge);
        Assert.Equal("2.8.0-alpha2", alpha1Check.LatestVersion);

        // 3. Alpha2 user (2.8.0-alpha2) receives stable v2.8.0
        string withStableJson = JsonSerializer.Serialize(new object[]
        {
            new
            {
                tag_name = "v2.8.0",
                draft = false,
                prerelease = false,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = 4096L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe" },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = 95L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarbor.Server-win-x64.exe.sha256" }
                }
            },
            new
            {
                tag_name = "v2.8.0-alpha2",
                draft = false,
                prerelease = true,
                html_url = "https://github.com/Cc-Cece/PicHarbor/releases/tag/v2.8.0-alpha2",
                assets = new[]
                {
                    new { name = "PicHarbor.Server-win-x64.exe", size = 4096L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-alpha2/PicHarbor.Server-win-x64.exe" },
                    new { name = "PicHarbor.Server-win-x64.exe.sha256", size = 95L, browser_download_url = "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-alpha2/PicHarbor.Server-win-x64.exe.sha256" }
                }
            }
        });
        var (opts3, store3) = CreateSettingsStore();
        var alpha2Svc = new ServerSelfUpdateService(opts3, store3, new ServerUpdateEnvironment(
            CurrentRidOverride: "win-x64",
            CurrentVersionOverride: "2.8.0-alpha2",
            IsPackagedOverride: true,
            EnableStartupAutoCheck: false,
            MessageHandlerFactory: () => new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(withStableJson, Encoding.UTF8, "application/json")
            })));
        ServerUpdateStatusDto alpha2Check = await alpha2Svc.CheckAsync(isAuto: false, TestContext.Current.CancellationToken);
        Assert.Equal("update_available", alpha2Check.Status);
        Assert.True(alpha2Check.HasUpdate);
        Assert.Equal("2.8.0", alpha2Check.LatestVersion);
    }

    [Theory]
    [InlineData("2.8.0-alpha6", "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-alpha6/PicHarborLoginHelper-macos.dmg")]
    [InlineData("2.8.0", "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0/PicHarborLoginHelper-macos.dmg")]
    [InlineData("2.8.0-rc1+abc123", "https://github.com/Cc-Cece/PicHarbor/releases/download/v2.8.0-rc1/PicHarborLoginHelper-macos.dmg")]
    // MinVer dev height versions have no matching tag: /latest/ is the only
    // resolvable fallback, and /latest/ must never be used for prerelease
    // builds because GitHub resolves it to the newest stable release.
    [InlineData("2.7.2-alpha.0.51+cdf010d", "https://github.com/Cc-Cece/PicHarbor/releases/latest/download/PicHarborLoginHelper-macos.dmg")]
    [InlineData("0.0.0", "https://github.com/Cc-Cece/PicHarbor/releases/latest/download/PicHarborLoginHelper-macos.dmg")]
    [InlineData(null, "https://github.com/Cc-Cece/PicHarbor/releases/latest/download/PicHarborLoginHelper-macos.dmg")]
    [InlineData("not-a-version", "https://github.com/Cc-Cece/PicHarbor/releases/latest/download/PicHarborLoginHelper-macos.dmg")]
    public void LoginHelperFallbackUrl_PointsAtOwnReleaseTag_ForReleaseBuilds(string? version, string expected)
    {
        string url = GooglePhotosEndpoints.BuildLoginHelperFallbackUrl("PicHarborLoginHelper-macos.dmg", version);
        Assert.Equal(expected, url);
    }
}
