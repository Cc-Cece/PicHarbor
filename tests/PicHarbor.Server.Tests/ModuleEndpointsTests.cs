using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using PicHarbor.AppServices.Modules;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ModuleEndpointsTests
{
    [Fact]
    public void WebAssets_ExposeModulesNavPanelApiAndThreeLocaleKeys()
    {
        string repoRoot = FindRepoRoot();
        string wwwroot = Path.Combine(repoRoot, "src", "PicHarbor.Server", "wwwroot");

        string html = File.ReadAllText(Path.Combine(wwwroot, "index.html"));
        string apiJs = File.ReadAllText(Path.Combine(wwwroot, "js", "api.js"));
        string storeJs = File.ReadAllText(Path.Combine(wwwroot, "js", "shell-store.js"));
        string mobileJs = File.ReadAllText(Path.Combine(wwwroot, "js", "mobile-shell.js"));
        string settingsJs = File.ReadAllText(Path.Combine(wwwroot, "js", "views", "settings-view.js"));
        string modulesJs = File.ReadAllText(Path.Combine(wwwroot, "js", "views", "modules-panel.js"));

        html.ShouldContain("data-settings-sub=\"modules\"");
        html.ShouldContain("id=\"settings-sec-modules\"");
        html.ShouldContain("id=\"settingsModulesContainer\"");
        storeJs.ShouldContain("\"modules\"");
        mobileJs.ShouldContain("SettingsNavModules");
        apiJs.ShouldContain("/api/modules");
        settingsJs.ShouldContain("initModulesPanel");
        modulesJs.ShouldContain("modulesApi");
        modulesJs.ShouldContain("dataset.moduleSettingsForm");

        string[] requiredKeys =
        [
            "SettingsNavModules",
            "ModulesCardTitle",
            "ModuleStateNotEnabled",
            "ModuleStateRunning",
            "ModuleStateStopped",
            "ModuleStateCrashed",
            "ModuleStateDisabled",
            "ModulesBtnEnable",
            "ModulesBtnDisable",
            "ModulesBtnUninstall",
            "ModulesBtnSaveSettings"
        ];

        foreach (string locale in new[] { "zh-CN", "en-US", "zh-HK" })
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(wwwroot, "locales", $"{locale}.json")));
            foreach (string key in requiredKeys)
            {
                doc.RootElement.TryGetProperty(key, out JsonElement val).ShouldBeTrue($"Missing '{key}' in {locale}.json");
                val.GetString().ShouldNotBeNullOrWhiteSpace();
            }

            JsonElement errors = doc.RootElement.GetProperty("errors");
            errors.TryGetProperty(ModuleErrorCodes.SignatureMissing, out _).ShouldBeTrue();
            errors.TryGetProperty(ModuleErrorCodes.SignatureInvalid, out _).ShouldBeTrue();
            errors.TryGetProperty(ModuleErrorCodes.ModuleBlacklisted, out _).ShouldBeTrue();
            errors.TryGetProperty(ModuleErrorCodes.CapabilityDenied, out _).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task ModuleEndpoints_FullCrudLifecycleAndSignatureRejection()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using ECDsa devKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ModuleTrustKeyRing keyRing = ModuleTrustKeyRing.WithAdditionalKeys(
        [
            ModuleTrustedPublicKey.FromECDsa("picharbor-server-test", devKey, ModuleTrustTiers.Official)
        ]);

        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.AddSingleton(new ModuleSignatureVerifier(keyRing));
            });

        using HttpClient client = host.CreateClient(out _);

        // Auth gate check
        (await client.GetAsync("/api/modules", ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Initial list is empty
        JsonObject list0 = (await client.GetFromJsonAsync<JsonObject>("/api/modules", ct))!;
        list0["hostApiVersion"]!.GetValue<string>().ShouldBe(ModuleConstants.HostApiVersion);
        list0["modules"]!.AsArray().Count.ShouldBe(0);

        // Prepare sample module dir inside host temp root
        string unsignedDir = Path.Combine(host.TempRoot, "unsigned-mod");
        CopySampleEchoModule(unsignedDir);

        // Unsigned package rejected with 403 MODULE_SIGNATURE_MISSING
        HttpResponseMessage unsignedResp = await client.PostAsJsonAsync(
            "/api/modules/install",
            new { path = unsignedDir },
            ct);
        unsignedResp.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonObject unsignedErr = (await unsignedResp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        unsignedErr["error"]!["code"]!.GetValue<string>().ShouldBe(ModuleErrorCodes.SignatureMissing);

        // Sign package -> install succeeds
        ModuleSignatureVerifier.SignPackageDirectory(unsignedDir, devKey, "picharbor-server-test");
        HttpResponseMessage installResp = await client.PostAsJsonAsync(
            "/api/modules/install",
            new { path = unsignedDir },
            ct);
        installResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject installBody = (await installResp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        installBody["module"]!["id"]!.GetValue<string>().ShouldBe("picharbor.sample.echo");
        installBody["module"]!["state"]!.GetValue<string>().ShouldBe("NotEnabled");

        // Enable -> Running
        HttpResponseMessage enableResp = await client.PostAsync("/api/modules/picharbor.sample.echo/enable", null, ct);
        enableResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject enableBody = (await enableResp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        enableBody["module"]!["state"]!.GetValue<string>().ShouldBe("Running");

        // Update settings -> persisted & notified
        HttpResponseMessage settingsResp = await client.PutAsJsonAsync(
            "/api/modules/picharbor.sample.echo/settings",
            new { values = new { greeting = "WebUI Hello", repeatCount = 2, uppercase = false, format = "bracketed" } },
            ct);
        settingsResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Invoke echo command
        HttpResponseMessage cmdResp = await client.PostAsJsonAsync(
            "/api/modules/picharbor.sample.echo/commands/echo",
            new { arguments = new { text = "test" } },
            ct);
        cmdResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject cmdBody = (await cmdResp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        cmdBody["result"]!["output"]!.GetValue<string>().ShouldBe("[WebUI Hello: test] | [WebUI Hello: test]");

        // Disable -> Stopped
        HttpResponseMessage disableResp = await client.PostAsync("/api/modules/picharbor.sample.echo/disable", null, ct);
        disableResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject disableBody = (await disableResp.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        disableBody["module"]!["state"]!.GetValue<string>().ShouldBe("Stopped");

        // Uninstall -> removed
        HttpResponseMessage deleteResp = await client.DeleteAsync("/api/modules/picharbor.sample.echo", ct);
        deleteResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonObject listAfter = (await client.GetFromJsonAsync<JsonObject>("/api/modules", ct))!;
        listAfter["modules"]!.AsArray().Count.ShouldBe(0);
    }

    [Fact]
    public async Task ModuleEndpoints_InProcessAspNetPipeline_ExercisesAuthAndFullModuleCrud()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-mod-inproc-" + Guid.NewGuid().ToString("N"));
        string dataDir = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(dataDir);

        using ECDsa devKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ModuleTrustKeyRing keyRing = ModuleTrustKeyRing.WithAdditionalKeys(
        [
            ModuleTrustedPublicKey.FromECDsa("picharbor-inproc-test", devKey, ModuleTrustTiers.Official)
        ]);

        string passwordHash = PasswordHasher.Hash(ServerTestHost.TestPassword, iterations: 10_000);
        var inMemoryServer = new InMemoryTestServer();
        await using WebApplication app = PicHarborServerApp.Build(
            Array.Empty<string>(),
            configureOptions: opts =>
            {
                opts.BindMode = ServerOptions.ModeLocal;
                opts.PasswordHash = passwordHash;
                opts.DataDir = dataDir;
                opts.ThumbnailCacheDir = Path.Combine(tempRoot, "thumbs");
            },
            overrideUrls: ["http://127.0.0.1:0"],
            configureServices: services =>
            {
                services.AddSingleton<IServer>(inMemoryServer);
                services.AddSingleton(new ModuleSignatureVerifier(keyRing));
            });

        try
        {
            await app.StartAsync(ct);

            // 0. Static Web UI shell & modules-panel.js served directly by PicHarborServerApp
            (int sHtml, string bHtml, _) = await inMemoryServer.SendAsync("GET", "/");
            sHtml.ShouldBe(StatusCodes.Status200OK);
            bHtml.ShouldContain("id=\"settings-sec-modules\"");

            (int sPanelJs, string bPanelJs, _) = await inMemoryServer.SendAsync("GET", "/js/views/modules-panel.js");
            sPanelJs.ShouldBe(StatusCodes.Status200OK);
            bPanelJs.ShouldContain("initModulesPanel");

            // 1. Unauthenticated request blocked with 401 AUTH_REQUIRED
            (int s0, string b0, _) = await inMemoryServer.SendAsync("GET", "/api/modules");
            s0.ShouldBe(StatusCodes.Status401Unauthorized);
            JsonNode.Parse(b0)!["error"]!["code"]!.GetValue<string>().ShouldBe("AUTH_REQUIRED");

            // 2. Login to acquire HttpOnly session cookie
            (int sLogin, _, string? cookieHeader) = await inMemoryServer.SendAsync(
                "POST",
                "/api/auth/login",
                jsonBody: JsonSerializer.Serialize(new { password = ServerTestHost.TestPassword }));
            sLogin.ShouldBe(StatusCodes.Status200OK);
            cookieHeader.ShouldNotBeNullOrWhiteSpace();

            // 3. Initial list is empty
            (int sList0, string bList0, _) = await inMemoryServer.SendAsync("GET", "/api/modules", cookie: cookieHeader);
            sList0.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bList0)!["modules"]!.AsArray().Count.ShouldBe(0);

            // 4. Unsigned package rejected with 403 MODULE_SIGNATURE_MISSING
            string pkgDir = Path.Combine(tempRoot, "sample-pkg");
            CopySampleEchoModule(pkgDir);
            (int sUnsigned, string bUnsigned, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/install",
                cookie: cookieHeader,
                jsonBody: JsonSerializer.Serialize(new { path = pkgDir }));
            sUnsigned.ShouldBe(StatusCodes.Status403Forbidden);
            JsonNode.Parse(bUnsigned)!["error"]!["code"]!.GetValue<string>().ShouldBe(ModuleErrorCodes.SignatureMissing);

            // 5. Sign package -> install -> NotEnabled
            ModuleSignatureVerifier.SignPackageDirectory(pkgDir, devKey, "picharbor-inproc-test");
            (int sInstall, string bInstall, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/install",
                cookie: cookieHeader,
                jsonBody: JsonSerializer.Serialize(new { path = pkgDir }));
            sInstall.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bInstall)!["module"]!["state"]!.GetValue<string>().ShouldBe("NotEnabled");

            // 6. Enable -> Running
            (int sEnable, string bEnable, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/picharbor.sample.echo/enable",
                cookie: cookieHeader);
            sEnable.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bEnable)!["module"]!["state"]!.GetValue<string>().ShouldBe("Running");

            // 7. Update settings -> persisted & notified
            (int sSet, string bSet, _) = await inMemoryServer.SendAsync(
                "PUT",
                "/api/modules/picharbor.sample.echo/settings",
                cookie: cookieHeader,
                jsonBody: JsonSerializer.Serialize(new
                {
                    values = new { greeting = "Server InProc", repeatCount = 2, uppercase = false, format = "bracketed" }
                }));
            sSet.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bSet)!["values"]!["greeting"]!.GetValue<string>().ShouldBe("Server InProc");

            // 8. Invoke echo command
            (int sCmd, string bCmd, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/picharbor.sample.echo/commands/echo",
                cookie: cookieHeader,
                jsonBody: JsonSerializer.Serialize(new { arguments = new { text = "ok" } }));
            sCmd.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bCmd)!["result"]!["output"]!.GetValue<string>().ShouldBe("[Server InProc: ok] | [Server InProc: ok]");

            // 9. Health check & logs
            (int sHealth, string bHealth, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/picharbor.sample.echo/health",
                cookie: cookieHeader);
            sHealth.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bHealth)!["status"]!["health"]!.GetValue<string>().ShouldBe("healthy");

            (int sLogs, string bLogs, _) = await inMemoryServer.SendAsync(
                "GET",
                "/api/modules/picharbor.sample.echo/logs",
                cookie: cookieHeader);
            sLogs.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bLogs)!["logs"]!.AsArray().Count.ShouldBeGreaterThan(0);

            // 10. Disable -> Stopped, then Uninstall
            (int sDisable, string bDisable, _) = await inMemoryServer.SendAsync(
                "POST",
                "/api/modules/picharbor.sample.echo/disable",
                cookie: cookieHeader);
            sDisable.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bDisable)!["module"]!["state"]!.GetValue<string>().ShouldBe("Stopped");

            (int sDel, _, _) = await inMemoryServer.SendAsync(
                "DELETE",
                "/api/modules/picharbor.sample.echo",
                cookie: cookieHeader);
            sDel.ShouldBe(StatusCodes.Status200OK);

            // 11. List empty again
            (int sList1, string bList1, _) = await inMemoryServer.SendAsync("GET", "/api/modules", cookie: cookieHeader);
            sList1.ShouldBe(StatusCodes.Status200OK);
            JsonNode.Parse(bList1)!["modules"]!.AsArray().Count.ShouldBe(0);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class InMemoryTestServer : IServer
    {
        private Func<IFeatureCollection, Task>? dispatcher;

        public IFeatureCollection Features { get; } = CreateFeatures();

        private static IFeatureCollection CreateFeatures()
        {
            var f = new FeatureCollection();
            var addrs = new ServerAddressesFeature();
            addrs.Addresses.Add("http://127.0.0.1:0");
            f.Set<IServerAddressesFeature>(addrs);
            return f;
        }

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull
        {
            dispatcher = async features =>
            {
                TContext ctx = application.CreateContext(features);
                Exception? ex = null;
                try
                {
                    await application.ProcessRequestAsync(ctx).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    ex = e;
                    throw;
                }
                finally
                {
                    application.DisposeContext(ctx, ex);
                }
            };
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() { }

        public async Task<(int StatusCode, string Body, string? SetCookie)> SendAsync(
            string method,
            string path,
            string? cookie = null,
            string? jsonBody = null)
        {
            IHeaderDictionary reqHeaders = new HeaderDictionary();
            if (!string.IsNullOrEmpty(cookie))
            {
                reqHeaders.Cookie = cookie;
            }

            Stream reqBody = Stream.Null;
            if (jsonBody is not null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                reqHeaders.ContentType = "application/json";
                reqHeaders.ContentLength = bytes.Length;
                reqBody = new MemoryStream(bytes);
            }

            string pathPart = path;
            string queryPart = "";
            int qIdx = path.IndexOf('?');
            if (qIdx >= 0)
            {
                pathPart = path[..qIdx];
                queryPart = path[qIdx..];
            }

            IHeaderDictionary respHeaders = new HeaderDictionary();
            var respBody = new MemoryStream();
            var reqFeature = new HttpRequestFeature
            {
                Protocol = "HTTP/1.1",
                Scheme = "http",
                Method = method,
                Path = pathPart,
                QueryString = queryPart,
                RawTarget = path,
                Headers = reqHeaders,
                Body = reqBody
            };
            var respFeature = new HttpResponseFeature
            {
                StatusCode = StatusCodes.Status200OK,
                Headers = respHeaders,
                Body = respBody
            };
            var bodyFeature = new StreamResponseBodyFeature(respBody);

            var features = new FeatureCollection();
            features.Set<IHttpRequestFeature>(reqFeature);
            features.Set<IHttpResponseFeature>(respFeature);
            features.Set<IHttpResponseBodyFeature>(bodyFeature);
            features.Set<IHttpRequestBodyDetectionFeature>(new SimpleBodyDetectionFeature(jsonBody is not null));
            features.Set<IHttpConnectionFeature>(new HttpConnectionFeature { RemoteIpAddress = IPAddress.Loopback, LocalIpAddress = IPAddress.Loopback });

            await dispatcher!(features).ConfigureAwait(false);
            await bodyFeature.CompleteAsync().ConfigureAwait(false);

            respBody.Position = 0;
            string text = await new StreamReader(respBody, Encoding.UTF8).ReadToEndAsync().ConfigureAwait(false);
            string? rawCookie = respHeaders.SetCookie.FirstOrDefault();
            return (respFeature.StatusCode, text, rawCookie?.Split(';', 2)[0]);
        }

        private sealed class SimpleBodyDetectionFeature(bool canHaveBody) : IHttpRequestBodyDetectionFeature
        {
            public bool CanHaveBody => canHaveBody;
        }
    }

    private static void CopySampleEchoModule(string dst)
    {
        string src = Path.Combine(FindRepoRoot(), "samples", "modules", "picharbor.sample.echo");
        Directory.CreateDirectory(dst);
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, file);
            if (rel.Contains("__pycache__", StringComparison.Ordinal) || rel.EndsWith(".pyc", StringComparison.Ordinal))
            {
                continue;
            }
            string target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "PicHarbor.sln"))) return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate PicHarbor.sln");
    }
}
