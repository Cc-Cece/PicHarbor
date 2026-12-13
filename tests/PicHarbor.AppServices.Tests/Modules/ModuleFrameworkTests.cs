using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicHarbor.AppServices.Modules;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.Modules;

public sealed class ModuleFrameworkTests : IDisposable
{
    private readonly string tempRoot;
    private readonly ECDsa testSigningKey;
    private readonly string testKeyId = "picharbor-test-key";
    private readonly ModuleTrustKeyRing testKeyRing;
    private readonly ModuleSignatureVerifier testVerifier;

    public ModuleFrameworkTests()
    {
        tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-mod-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        testSigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        testKeyRing = ModuleTrustKeyRing.WithAdditionalKeys(
        [
            ModuleTrustedPublicKey.FromECDsa(testKeyId, testSigningKey, ModuleTrustTiers.Official)
        ]);
        testVerifier = new ModuleSignatureVerifier(testKeyRing);
    }

    public void Dispose()
    {
        testSigningKey.Dispose();
        try
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    #region Manifest Parsing & Validation

    [Fact]
    public void ManifestParser_AcceptsValidManifestAcrossAllFourExecutionLayersAndEgressDeclaration()
    {
        foreach (string layer in new[]
        {
            ModuleExecutionLayers.NativeProcess,
            ModuleExecutionLayers.Declarative,
            ModuleExecutionLayers.JsSandbox,
            ModuleExecutionLayers.RemoteServer
        })
        {
            string entryBlock = layer == ModuleExecutionLayers.NativeProcess
                ? """ "entry": { "command": "@python", "args": ["main.py"], "workingDirectory": "." } """
                : """ "declarative": { "surface": "settings" } """;

            string json = $$"""
            {
              "schemaVersion": 1,
              "id": "picharbor.test.{{layer.Replace("_", "-")}}",
              "name": "Test Module",
              "version": "1.2.3-beta.1",
              "author": "PicHarbor",
              "trustTier": "official",
              "minHostApiVersion": "1.0",
              "execution": {
                "kind": "{{layer}}",
                "supportedLayers": ["{{layer}}", "native_process"],
                {{entryBlock}}
              },
              "capabilities": ["logging", "settings.read", "network.egress"],
              "networkEgress": {
                "protocols": ["https", "socks5"],
                "allowedHosts": ["example.com"]
              },
              "contributions": {
                "commands": [{ "id": "ping", "title": "Ping" }],
                "events": ["host.ping"],
                "settings": [
                  { "key": "strKey", "type": "string", "default": "abc", "labelKey": "k.str", "minLength": 1, "maxLength": 10 },
                  { "key": "intKey", "type": "integer", "default": 5, "labelKey": "k.int", "min": 1, "max": 10 },
                  { "key": "numKey", "type": "number", "default": 0.5, "labelKey": "k.num", "min": 0.0, "max": 1.0 },
                  { "key": "boolKey", "type": "boolean", "default": true, "labelKey": "k.bool" },
                  {
                    "key": "selKey",
                    "type": "select",
                    "default": "a",
                    "labelKey": "k.sel",
                    "options": [
                      { "value": "a", "labelKey": "k.sel.a" },
                      { "value": "b", "labelKey": "k.sel.b" }
                    ]
                  }
                ]
              }
            }
            """;

            ModuleManifest parsed = ModuleManifestParser.ParseAndValidate(json);
            parsed.Execution!.Kind.ShouldBe(layer);
            parsed.Capabilities.ShouldContain(ModuleCapabilities.NetworkEgress);
            parsed.NetworkEgress!.Protocols.ShouldContain("socks5");
            parsed.Contributions.Settings.Count.ShouldBe(5);
        }
    }

    [Theory]
    [InlineData("INVALID_ID", "1.0.0", "1.0", ModuleErrorCodes.ManifestInvalid)]
    [InlineData("picharbor.bad.ver", "not-semver", "1.0", ModuleErrorCodes.ManifestInvalid)]
    [InlineData("picharbor.future.minor", "1.0.0", "1.5", ModuleErrorCodes.IncompatibleHostApi)]
    [InlineData("picharbor.future.major", "1.0.0", "2.0", ModuleErrorCodes.IncompatibleHostApi)]
    public void ManifestParser_RejectsInvalidMetadataOrIncompatibleHostApi(
        string id,
        string version,
        string minHostApi,
        string expectedCode)
    {
        string json = $$"""
        {
          "schemaVersion": 1,
          "id": "{{id}}",
          "name": "Bad Module",
          "version": "{{version}}",
          "author": "PicHarbor",
          "trustTier": "official",
          "minHostApiVersion": "{{minHostApi}}",
          "execution": {
            "kind": "native_process",
            "entry": { "command": "@python", "args": ["main.py"] }
          },
          "capabilities": ["logging"]
        }
        """;

        var ex = Should.Throw<ModuleFrameworkException>(() => ModuleManifestParser.ParseAndValidate(json));
        ex.ErrorCode.ShouldBe(expectedCode);
    }

    [Fact]
    public void ManifestParser_RejectsUnknownCapabilityPathTraversalAndInvalidSettingSchema()
    {
        string traversalJson = """
        {
          "schemaVersion": 1,
          "id": "picharbor.bad.path",
          "name": "Bad Path",
          "version": "1.0.0",
          "author": "PicHarbor",
          "trustTier": "official",
          "minHostApiVersion": "1.0",
          "execution": {
            "kind": "native_process",
            "entry": { "command": "../escape.sh", "args": [] }
          }
        }
        """;
        Should.Throw<ModuleFrameworkException>(() => ModuleManifestParser.ParseAndValidate(traversalJson))
            .ErrorCode.ShouldBe(ModuleErrorCodes.ManifestInvalid);

        string unknownCapJson = """
        {
          "schemaVersion": 1,
          "id": "picharbor.bad.cap",
          "name": "Bad Cap",
          "version": "1.0.0",
          "author": "PicHarbor",
          "trustTier": "official",
          "minHostApiVersion": "1.0",
          "execution": {
            "kind": "native_process",
            "entry": { "command": "@python", "args": ["main.py"] }
          },
          "capabilities": ["filesystem.root"]
        }
        """;
        Should.Throw<ModuleFrameworkException>(() => ModuleManifestParser.ParseAndValidate(unknownCapJson))
            .ErrorCode.ShouldBe(ModuleErrorCodes.ManifestInvalid);

        string badDefaultJson = """
        {
          "schemaVersion": 1,
          "id": "picharbor.bad.setting",
          "name": "Bad Setting",
          "version": "1.0.0",
          "author": "PicHarbor",
          "trustTier": "official",
          "minHostApiVersion": "1.0",
          "execution": {
            "kind": "native_process",
            "entry": { "command": "@python", "args": ["main.py"] }
          },
          "contributions": {
            "settings": [
              { "key": "count", "type": "integer", "default": 99, "min": 1, "max": 10, "labelKey": "k.count" }
            ]
          }
        }
        """;
        Should.Throw<ModuleFrameworkException>(() => ModuleManifestParser.ParseAndValidate(badDefaultJson))
            .ErrorCode.ShouldBe(ModuleErrorCodes.SettingsInvalid);
    }

    #endregion

    #region Official ECDSA Signature Verification (Valid, Invalid, Unsigned)

    [Fact]
    public void SignatureVerification_ValidUnsignedAndInvalidPathsAreEnforced()
    {
        // Path 1: Unsigned package -> MODULE_SIGNATURE_MISSING
        string unsignedDir = CreatePythonModuleDir("picharbor.sig.test", MinimalValidPythonScript(), sign: false);
        ModuleManifest manifest = ModuleManifestParser.LoadFromDirectory(unsignedDir);
        Should.Throw<ModuleFrameworkException>(() => testVerifier.VerifyPackageDirectory(unsignedDir, manifest))
            .ErrorCode.ShouldBe(ModuleErrorCodes.SignatureMissing);

        // Path 2: Valid ECDSA P-256 signature -> succeeds
        ModuleSignatureVerifier.SignPackageDirectory(unsignedDir, testSigningKey, testKeyId);
        ModuleSignatureVerificationResult ok = testVerifier.VerifyPackageDirectory(unsignedDir, manifest);
        ok.KeyId.ShouldBe(testKeyId);
        ok.TrustTier.ShouldBe(ModuleTrustTiers.Official);
        ok.VerifiedFileCount.ShouldBeGreaterThanOrEqualTo(2);

        // Path 2b: Same dev-signed package MUST be rejected by OfficialDefault (production picharbor-2026 keyring!)
        var officialOnlyVerifier = new ModuleSignatureVerifier(ModuleTrustKeyRing.OfficialDefault);
        Should.Throw<ModuleFrameworkException>(() => officialOnlyVerifier.VerifyPackageDirectory(unsignedDir, manifest))
            .ErrorCode.ShouldBe(ModuleErrorCodes.SignatureKey);

        // Path 3a: Tampered signature bytes -> MODULE_SIGNATURE_INVALID (or FORMAT if DER broken)
        string tamperedSigDir = CreatePythonModuleDir("picharbor.sig.tampered", MinimalValidPythonScript(), sign: true);
        string sigPath = Path.Combine(tamperedSigDir, ModuleConstants.SignatureFileName);
        JsonObject sigObj = JsonNode.Parse(File.ReadAllText(sigPath))!.AsObject();
        using (ECDsa wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            byte[] payloadBytes = Convert.FromBase64String(sigObj["payload"]!.GetValue<string>());
            byte[] badSig = wrongKey.SignData(payloadBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            sigObj["signature"] = Convert.ToBase64String(badSig);
        }
        File.WriteAllText(sigPath, sigObj.ToJsonString());
        ModuleManifest tamperedManifest = ModuleManifestParser.LoadFromDirectory(tamperedSigDir);
        Should.Throw<ModuleFrameworkException>(() => testVerifier.VerifyPackageDirectory(tamperedSigDir, tamperedManifest))
            .ErrorCode.ShouldBe(ModuleErrorCodes.SignatureInvalid);

        // Path 3b: Tampered file content after signing -> MODULE_PACKAGE_INTEGRITY_FAILED
        string modifiedFileDir = CreatePythonModuleDir("picharbor.sig.modified", MinimalValidPythonScript(), sign: true);
        File.AppendAllText(Path.Combine(modifiedFileDir, "main.py"), "\n# tampered\n");
        ModuleManifest modManifest = ModuleManifestParser.LoadFromDirectory(modifiedFileDir);
        Should.Throw<ModuleFrameworkException>(() => testVerifier.VerifyPackageDirectory(modifiedFileDir, modManifest))
            .ErrorCode.ShouldBe(ModuleErrorCodes.PackageIntegrityFailed);

        // Path 3c: Extra unsigned file injected -> MODULE_PACKAGE_INTEGRITY_FAILED
        string injectedFileDir = CreatePythonModuleDir("picharbor.sig.injected", MinimalValidPythonScript(), sign: true);
        File.WriteAllText(Path.Combine(injectedFileDir, "evil.py"), "print('hi')");
        ModuleManifest injManifest = ModuleManifestParser.LoadFromDirectory(injectedFileDir);
        Should.Throw<ModuleFrameworkException>(() => testVerifier.VerifyPackageDirectory(injectedFileDir, injManifest))
            .ErrorCode.ShouldBe(ModuleErrorCodes.PackageIntegrityFailed);
    }

    [Fact]
    public async Task Install_RejectsThirdPartyUnsignedAndZipSlipPackages()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        string unsignedDir = CreatePythonModuleDir("picharbor.unsigned.mod", MinimalValidPythonScript(), sign: false);
        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.InstallFromDirectoryAsync(unsignedDir, ct: ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.SignatureMissing);

        // Zip-Slip path traversal archive must be rejected
        string badZip = Path.Combine(tempRoot, "zipslip.zip");
        using (ZipArchive archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("../escape.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("bad");
        }
        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.InstallFromZipAsync(badZip, ct: ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.ArchiveInvalid);
    }

    #endregion

    #region Lifecycle State Machine, Blacklist, and Execution Layer Gate

    [Fact]
    public async Task LifecycleStateMachine_TransitionsCleanlyThroughInstallEnableStopAndUninstall()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        string pkgDir = CreatePythonModuleDir("picharbor.lifecycle.demo", MinimalValidPythonScript(), sign: true);
        string zipPath = PackDirectoryToZip(pkgDir, "lifecycle.zip");

        // Install from zip -> NotEnabled
        ModuleInfoSnapshot installed = await manager.InstallFromZipAsync(zipPath, ct: ct);
        installed.Id.ShouldBe("picharbor.lifecycle.demo");
        installed.State.ShouldBe(ModuleLifecycleState.NotEnabled);
        installed.Enabled.ShouldBeFalse();

        // Enable -> Running
        ModuleInfoSnapshot running = await manager.EnableAsync(installed.Id, ct);
        running.State.ShouldBe(ModuleLifecycleState.Running);
        running.Enabled.ShouldBeTrue();
        running.ProcessId.ShouldNotBeNull();

        // Health check works while running
        ModuleReportedStatus health = await manager.CheckHealthAsync(installed.Id, ct);
        health.Health.ShouldBe("healthy");

        // Disable -> Stopped
        ModuleInfoSnapshot stopped = await manager.DisableAsync(installed.Id, ct);
        stopped.State.ShouldBe(ModuleLifecycleState.Stopped);
        stopped.Enabled.ShouldBeFalse();
        stopped.ProcessId.ShouldBeNull();

        // Re-enable -> Running again
        ModuleInfoSnapshot restarted = await manager.EnableAsync(installed.Id, ct);
        restarted.State.ShouldBe(ModuleLifecycleState.Running);

        // Uninstall -> removed
        await manager.UninstallAsync(installed.Id, ct);
        manager.GetModule(installed.Id).ShouldBeNull();
        manager.ListModules().ShouldBeEmpty();
    }

    [Fact]
    public async Task BlacklistCheckpoints_BlockInstallAndDisableOnEnable()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        // 1. Pre-blacklisted module cannot be installed
        manager.Blacklist.Add(new ModuleBlacklistEntry(
            "picharbor.blocked.install",
            Version: null,
            Reason: "Security advisory #1",
            AddedAtUtc: DateTimeOffset.UtcNow));

        string blockedPkg = CreatePythonModuleDir("picharbor.blocked.install", MinimalValidPythonScript(), sign: true);
        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.InstallFromDirectoryAsync(blockedPkg, ct: ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.ModuleBlacklisted);

        // 2. Already-installed module added to blacklist -> blocked on enable & marked Disabled
        string laterBlockedPkg = CreatePythonModuleDir("picharbor.blocked.enable", MinimalValidPythonScript(), sign: true);
        await manager.InstallFromDirectoryAsync(laterBlockedPkg, ct: ct);

        manager.Blacklist.Add(new ModuleBlacklistEntry(
            "picharbor.blocked.enable",
            Version: "1.0.0",
            Reason: "Revoked version 1.0.0",
            AddedAtUtc: DateTimeOffset.UtcNow));

        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.EnableAsync("picharbor.blocked.enable", ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.ModuleBlacklisted);

        ModuleInfoSnapshot? snapshot = manager.GetModule("picharbor.blocked.enable");
        snapshot.ShouldNotBeNull();
        snapshot.State.ShouldBe(ModuleLifecycleState.Disabled);
        snapshot.DisabledReason.ShouldBe("Revoked version 1.0.0");
    }

    [Fact]
    public async Task UnsupportedExecutionLayer_InstallsManifestCleanlyButRejectsEnable()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        string dir = Path.Combine(tempRoot, "pkg-js-sandbox");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "module.json"), """
        {
          "schemaVersion": 1,
          "id": "picharbor.future.jssandbox",
          "name": "Future JS Sandbox Module",
          "version": "1.0.0",
          "author": "PicHarbor",
          "trustTier": "official",
          "minHostApiVersion": "1.0",
          "execution": {
            "kind": "js_sandbox",
            "supportedLayers": ["js_sandbox"],
            "script": "index.js"
          },
          "capabilities": ["logging"]
        }
        """);
        File.WriteAllText(Path.Combine(dir, "index.js"), "export default {};");
        ModuleSignatureVerifier.SignPackageDirectory(dir, testSigningKey, testKeyId);

        ModuleInfoSnapshot installed = await manager.InstallFromDirectoryAsync(dir, ct: ct);
        installed.ExecutionKind.ShouldBe(ModuleExecutionLayers.JsSandbox);

        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.EnableAsync(installed.Id, ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.UnsupportedExecutionLayer);
    }

    #endregion

    #region RPC Handshake, Capability Negotiation & Strict Permission Enforcement

    [Fact]
    public async Task Handshake_RejectsIncompatibleProtocolVersionAndUngrantedCapabilityClaim()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        // Incompatible protocolVersion 2.0
        string badProtoScript = """
        import json, sys
        for line in sys.stdin:
            msg = json.loads(line)
            if msg.get("method") == "module.initialize":
                print(json.dumps({"jsonrpc": "2.0", "id": msg["id"], "result": {"protocolVersion": "2.0", "acceptedCapabilities": []}}), flush=True)
        """;
        string dir1 = CreatePythonModuleDir("picharbor.bad.proto", badProtoScript, sign: true);
        await manager.InstallFromDirectoryAsync(dir1, ct: ct);
        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.EnableAsync("picharbor.bad.proto", ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.HandshakeFailed);

        // Claiming capability not in grantedCapabilities
        string greedyCapScript = """
        import json, sys
        for line in sys.stdin:
            msg = json.loads(line)
            if msg.get("method") == "module.initialize":
                print(json.dumps({"jsonrpc": "2.0", "id": msg["id"], "result": {"protocolVersion": "1.0", "acceptedCapabilities": ["logging", "settings.write"]}}), flush=True)
        """;
        string dir2 = CreatePythonModuleDir("picharbor.greedy.cap", greedyCapScript, capabilities: ["logging"], sign: true);
        await manager.InstallFromDirectoryAsync(dir2, ct: ct);
        (await Should.ThrowAsync<ModuleFrameworkException>(() => manager.EnableAsync("picharbor.greedy.cap", ct)))
            .ErrorCode.ShouldBe(ModuleErrorCodes.HandshakeFailed);
    }

    [Fact]
    public async Task CapabilityEnforcement_DeniesEveryUndeclaredHostApiAndStubsNetworkEgress()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ModuleManager manager = CreateManager();

        // Module only declares logging + commands.register + network.egress (NOT settings.read, settings.write, status.report, events.subscribe)
        string probeScript = """
        import json, sys, threading
        lock = threading.Lock()
        pending = {}
        next_id = 0

        def send(obj):
            with lock:
                print(json.dumps(obj), flush=True)

        def call_host(method, params):
            global next_id
            next_id += 1
            rid = next_id
            ev = threading.Event()
            box = []
            pending[rid] = (ev, box)
            send({"jsonrpc": "2.0", "id": rid, "method": method, "params": params})
            ev.wait(5)
            return box[0]

        def handle(msg):
            method = msg.get("method")
            rid = msg.get("id")
            if method == "module.initialize":
                send({"jsonrpc": "2.0", "id": rid, "result": {"protocolVersion": "1.0", "acceptedCapabilities": msg["params"]["grantedCapabilities"]}})
            elif method == "module.start":
                call_host("host.commands.register", {"commands": ["probe"]})
                send({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}})
            elif method == "module.command.invoke":
                results = {
                    "log_ok": call_host("host.log", {"level": "info", "message": "allowed"}),
                    "settings_read": call_host("host.settings.get", {}),
                    "settings_write": call_host("host.settings.set", {"values": {"x": "y"}}),
                    "status_report": call_host("host.status.report", {"health": "healthy", "summary": "hi"}),
                    "events_sub": call_host("host.events.subscribe", {"topics": ["host.ping"]}),
                    "undeclared_cmd": call_host("host.commands.register", {"commands": ["secret_cmd"]}),
                    "network_egress": call_host("host.network.egress", {"protocol": "https", "host": "example.com", "port": 443}),
                }
                send({"jsonrpc": "2.0", "id": rid, "result": results})
            elif method == "module.stop":
                send({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}})
                sys.exit(0)

        for raw in sys.stdin:
            msg = json.loads(raw)
            if "method" in msg:
                threading.Thread(target=handle, args=(msg,), daemon=True).start()
            elif "id" in msg and msg["id"] in pending:
                ev, box = pending.pop(msg["id"])
                box.append(msg)
                ev.set()
        """;

        string dir = CreatePythonModuleDir(
            "picharbor.cap.probe",
            probeScript,
            capabilities: ["logging", "commands.register", "network.egress"],
            commands: ["probe"],
            sign: true);

        await manager.InstallFromDirectoryAsync(dir, ct: ct);
        await manager.EnableAsync("picharbor.cap.probe", ct);

        JsonObject result = (await manager.InvokeCommandAsync("picharbor.cap.probe", "probe", ct: ct))!.AsObject();

        // Allowed capability succeeds
        result["log_ok"]!["result"]!["ok"]!.GetValue<bool>().ShouldBeTrue();

        // Undeclared capabilities are rejected with -32003 + MODULE_CAPABILITY_DENIED
        foreach (string deniedKey in new[] { "settings_read", "settings_write", "status_report", "events_sub" })
        {
            JsonObject err = result[deniedKey]!["error"]!.AsObject();
            err["code"]!.GetValue<int>().ShouldBe(ModuleJsonRpcTransport.ErrorCapabilityDenied);
            err["data"]!["errorCode"]!.GetValue<string>().ShouldBe(ModuleErrorCodes.CapabilityDenied);
        }

        // Undeclared command registration rejected
        result["undeclared_cmd"]!["error"]!["data"]!["errorCode"]!.GetValue<string>().ShouldBe(ModuleErrorCodes.CommandFailed);

        // Declared network.egress returns -32004 CAPABILITY_NOT_IMPLEMENTED in v1
        JsonObject egressErr = result["network_egress"]!["error"]!.AsObject();
        egressErr["code"]!.GetValue<int>().ShouldBe(ModuleJsonRpcTransport.ErrorCapabilityNotImplemented);
        egressErr["data"]!["errorCode"]!.GetValue<string>().ShouldBe(ModuleErrorCodes.CapabilityNotImplemented);
    }

    #endregion

    #region Settings Persistence & Change Notification

    [Fact]
    public async Task Settings_PersistAcrossRestartValidateSchemaAndNotifyRunningModule()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string modulesRoot = Path.Combine(tempRoot, "persist-root");

        string dir = CreatePythonModuleDir(
            "picharbor.settings.demo",
            SettingsWatcherPythonScript(),
            capabilities: ["logging", "settings.read", "commands.register"],
            commands: ["inspect"],
            includeSettingsSchema: true,
            sign: true);

        await using (ModuleManager manager1 = CreateManager(modulesRoot))
        {
            ModuleInfoSnapshot installed = await manager1.InstallFromDirectoryAsync(dir, ct: ct);
            installed.Settings["greeting"]!.GetValue<string>().ShouldBe("Hello");
            installed.Settings["repeatCount"]!.GetValue<long>().ShouldBe(1);

            await manager1.EnableAsync(installed.Id, ct);

            // Invalid setting update rejected
            (await Should.ThrowAsync<ModuleFrameworkException>(() =>
                manager1.UpdateSettingsAsync(installed.Id, new JsonObject { ["repeatCount"] = 999 }, ct)))
                .ErrorCode.ShouldBe(ModuleErrorCodes.SettingsInvalid);

            (await Should.ThrowAsync<ModuleFrameworkException>(() =>
                manager1.UpdateSettingsAsync(installed.Id, new JsonObject { ["unknownKey"] = "x" }, ct)))
                .ErrorCode.ShouldBe(ModuleErrorCodes.SettingsInvalid);

            // Valid update persists and notifies running module
            JsonObject updated = await manager1.UpdateSettingsAsync(
                installed.Id,
                new JsonObject { ["greeting"] = "Hi Updated", ["repeatCount"] = 4 },
                ct);
            updated["greeting"]!.GetValue<string>().ShouldBe("Hi Updated");
            updated["repeatCount"]!.GetValue<long>().ShouldBe(4);

            // Poll briefly for async notification delivery to the child process
            JsonObject? inspected = null;
            for (int i = 0; i < 20; i++)
            {
                inspected = (await manager1.InvokeCommandAsync(installed.Id, "inspect", ct: ct))!.AsObject();
                if (inspected["notifyCount"]!.GetValue<int>() >= 1)
                {
                    break;
                }
                await Task.Delay(50, ct);
            }

            inspected.ShouldNotBeNull();
            inspected["notifyCount"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
            inspected["settings"]!["greeting"]!.GetValue<string>().ShouldBe("Hi Updated");
            inspected["settings"]!["repeatCount"]!.GetValue<int>().ShouldBe(4);
        }

        // Verify persisted across a brand new ModuleManager instance
        await using (ModuleManager manager2 = CreateManager(modulesRoot))
        {
            JsonObject reloaded = manager2.GetSettings("picharbor.settings.demo");
            reloaded["greeting"]!.GetValue<string>().ShouldBe("Hi Updated");
            reloaded["repeatCount"]!.GetValue<long>().ShouldBe(4);
        }
    }

    #endregion

    #region Crash Auto-Restart Upper Limit

    [Fact]
    public async Task CrashSupervision_AutoRestartsUpToLimitThenMarksCrashedWithoutAffectingHost()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string crashyScript = """
        import json, os, sys, threading, time
        for raw in sys.stdin:
            msg = json.loads(raw)
            method = msg.get("method")
            rid = msg.get("id")
            if method == "module.initialize":
                print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"protocolVersion": "1.0", "acceptedCapabilities": []}}), flush=True)
            elif method == "module.start":
                print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}}), flush=True)
                def crash_soon():
                    time.sleep(0.08)
                    os._exit(42)
                threading.Thread(target=crash_soon, daemon=True).start()
        """;

        string dir = CreatePythonModuleDir("picharbor.crashy.demo", crashyScript, capabilities: [], sign: true);
        await using ModuleManager manager = CreateManager(maxAutoRestarts: 2, restartBackoff: TimeSpan.FromMilliseconds(80));
        await manager.InstallFromDirectoryAsync(dir, ct: ct);
        await manager.EnableAsync("picharbor.crashy.demo", ct);

        // Wait until auto-restarts exhaust (initial run + 2 restarts = 3 crashes -> Crashed state)
        ModuleInfoSnapshot? finalSnap = null;
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            finalSnap = manager.GetModule("picharbor.crashy.demo");
            if (finalSnap?.State == ModuleLifecycleState.Crashed)
            {
                break;
            }
            await Task.Delay(100, ct);
        }

        finalSnap.ShouldNotBeNull();
        finalSnap.State.ShouldBe(ModuleLifecycleState.Crashed);
        finalSnap.Enabled.ShouldBeFalse();
        finalSnap.RestartCount.ShouldBe(2);
        finalSnap.MaxAutoRestarts.ShouldBe(2);
        finalSnap.CrashHistory.Count.ShouldBeGreaterThanOrEqualTo(3);
        finalSnap.CrashHistory.ShouldAllBe(c => c.ExitCode == 42);
        finalSnap.LastError.ShouldNotBeNullOrWhiteSpace();
    }

    #endregion

    #region Official Sample Module (Python SDK + Python Signer) End-to-End

    [Fact]
    public async Task OfficialSampleEchoModule_EndToEndWithPythonSdkAndPythonSigner()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string repoRoot = FindRepoRoot();
        string sampleSrc = Path.Combine(repoRoot, "samples", "modules", "picharbor.sample.echo");
        string sdkRoot = Path.Combine(repoRoot, "sdk", "python");

        string demoWorkDir = Path.Combine(tempRoot, "sample-e2e");
        string pkgCopy = Path.Combine(demoWorkDir, "pkg");
        string privKeyPath = Path.Combine(demoWorkDir, "dev-private.json");
        string keyringPath = Path.Combine(demoWorkDir, "dev-keyring.json");
        string zipPath = Path.Combine(demoWorkDir, "picharbor.sample.echo.zip");

        CopyDir(sampleSrc, pkgCopy);

        // Use the pure-Python signing tool to generate a keypair, sign, and zip the sample module
        RunPython(sdkRoot, ["-m", "picharbor_module.signing", "keygen", "--key-id", "picharbor-py-dev", "--private-out", privKeyPath, "--keyring-out", keyringPath]);
        RunPython(sdkRoot, ["-m", "picharbor_module.signing", "sign", "--dir", pkgCopy, "--private-key", privKeyPath, "--zip-out", zipPath]);

        ModuleTrustKeyRing pyKeyRing = ModuleTrustKeyRing.LoadWithAdditionalKeysFile(keyringPath);
        await using var manager = new ModuleManager(
            new ModuleManagerOptions
            {
                ModulesRootDirectory = Path.Combine(demoWorkDir, "modules-root"),
                HealthCheckInterval = TimeSpan.Zero
            },
            new ModuleSignatureVerifier(pyKeyRing));

        // 1. Install from zip
        ModuleInfoSnapshot installed = await manager.InstallFromZipAsync(zipPath, ct: ct);
        installed.Id.ShouldBe("picharbor.sample.echo");
        installed.State.ShouldBe(ModuleLifecycleState.NotEnabled);
        installed.SignatureKeyId.ShouldBe("picharbor-py-dev");
        installed.I18n.ShouldNotBeNull();
        installed.I18n.Keys.ShouldContain("zh-CN");
        installed.I18n.Keys.ShouldContain("en-US");
        installed.I18n.Keys.ShouldContain("zh-HK");

        // 2. Enable -> handshake, settings read, status report, commands registered, events subscribed
        ModuleInfoSnapshot running = await manager.EnableAsync("picharbor.sample.echo", ct);
        running.State.ShouldBe(ModuleLifecycleState.Running);
        running.RegisteredCommands.ShouldContain("echo");
        running.RegisteredCommands.ShouldContain("status");
        running.SubscribedEvents.ShouldContain("host.ping");
        running.ReportedStatus.ShouldNotBeNull();
        running.ReportedStatus.Health.ShouldBe("healthy");

        // 3. Invoke echo command with default settings
        JsonObject echo1 = (await manager.InvokeCommandAsync(
            "picharbor.sample.echo",
            "echo",
            new JsonObject { ["text"] = "world" },
            ct))!.AsObject();
        echo1["output"]!.GetValue<string>().ShouldBe("Hello from PicHarbor: world");

        // 4. Update settings & verify module.settings.changed updates live output
        await manager.UpdateSettingsAsync(
            "picharbor.sample.echo",
            new JsonObject
            {
                ["greeting"] = "Ahoy",
                ["repeatCount"] = 2,
                ["uppercase"] = true,
                ["format"] = "bracketed"
            },
            ct);

        JsonObject echo2 = (await manager.InvokeCommandAsync(
            "picharbor.sample.echo",
            "echo",
            new JsonObject { ["text"] = "harbor" },
            ct))!.AsObject();
        echo2["output"]!.GetValue<string>().ShouldBe("[AHOY: HARBOR] | [AHOY: HARBOR]");

        // 5. Publish host event and verify sample module received it
        await manager.PublishEventAsync("host.ping", new JsonObject { ["seq"] = 7 }, ct);
        JsonObject? statusRes = null;
        for (int i = 0; i < 20; i++)
        {
            statusRes = (await manager.InvokeCommandAsync("picharbor.sample.echo", "status", ct: ct))!.AsObject();
            if (statusRes["eventsReceived"]!.AsArray().Count >= 1)
            {
                break;
            }
            await Task.Delay(50, ct);
        }
        statusRes.ShouldNotBeNull();
        statusRes["eventsReceived"]!.AsArray().Count.ShouldBe(1);
        statusRes["eventsReceived"]![0]!["topic"]!.GetValue<string>().ShouldBe("host.ping");

        // 6. Disable -> graceful stop
        ModuleInfoSnapshot stopped = await manager.DisableAsync("picharbor.sample.echo", ct);
        stopped.State.ShouldBe(ModuleLifecycleState.Stopped);
        stopped.RecentLogs.ShouldContain(l => l.Message.Contains("Echo sample module started", StringComparison.Ordinal));
    }

    #endregion

    #region Helpers

    private ModuleManager CreateManager(
        string? rootDir = null,
        int maxAutoRestarts = 3,
        TimeSpan? restartBackoff = null)
    {
        return new ModuleManager(
            new ModuleManagerOptions
            {
                ModulesRootDirectory = rootDir ?? Path.Combine(tempRoot, "mgr-" + Guid.NewGuid().ToString("N")),
                MaxAutoRestarts = maxAutoRestarts,
                RestartBackoff = restartBackoff ?? TimeSpan.FromMilliseconds(50),
                HealthCheckInterval = TimeSpan.Zero,
                HandshakeTimeout = TimeSpan.FromSeconds(10),
                GracefulStopTimeout = TimeSpan.FromSeconds(3)
            },
            testVerifier);
    }

    private string CreatePythonModuleDir(
        string id,
        string mainPyContent,
        string[]? capabilities = null,
        string[]? commands = null,
        bool includeSettingsSchema = false,
        bool sign = true)
    {
        string dir = Path.Combine(tempRoot, "pkg-" + id + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        var capsArr = new JsonArray((capabilities ?? ["logging", "settings.read", "status.report"]).Select(c => JsonValue.Create(c)).ToArray());
        var cmdsArr = new JsonArray((commands ?? []).Select(c => new JsonObject { ["id"] = c, ["title"] = c }).ToArray());
        var settingsArr = new JsonArray();
        if (includeSettingsSchema)
        {
            settingsArr.Add(new JsonObject
            {
                ["key"] = "greeting",
                ["type"] = "string",
                ["default"] = "Hello",
                ["labelKey"] = "setting.greeting",
                ["required"] = true
            });
            settingsArr.Add(new JsonObject
            {
                ["key"] = "repeatCount",
                ["type"] = "integer",
                ["default"] = 1,
                ["min"] = 1,
                ["max"] = 10,
                ["labelKey"] = "setting.repeatCount"
            });
        }

        var manifest = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["id"] = id,
            ["name"] = id,
            ["version"] = "1.0.0",
            ["author"] = "PicHarbor Test",
            ["trustTier"] = "official",
            ["minHostApiVersion"] = "1.0",
            ["execution"] = new JsonObject
            {
                ["kind"] = "native_process",
                ["supportedLayers"] = new JsonArray("native_process"),
                ["entry"] = new JsonObject
                {
                    ["command"] = "@python",
                    ["args"] = new JsonArray("main.py"),
                    ["workingDirectory"] = "."
                }
            },
            ["capabilities"] = capsArr,
            ["contributions"] = new JsonObject
            {
                ["commands"] = cmdsArr,
                ["settings"] = settingsArr
            }
        };

        File.WriteAllText(Path.Combine(dir, ModuleConstants.ManifestFileName), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "main.py"), mainPyContent, new UTF8Encoding(false));

        if (sign)
        {
            ModuleSignatureVerifier.SignPackageDirectory(dir, testSigningKey, testKeyId);
        }

        return dir;
    }

    private string PackDirectoryToZip(string dir, string zipName)
    {
        string zipPath = Path.Combine(tempRoot, zipName);
        if (File.Exists(zipPath)) File.Delete(zipPath);
        ZipFile.CreateFromDirectory(dir, zipPath);
        return zipPath;
    }

    private static string MinimalValidPythonScript() => """
    import json, sys
    for raw in sys.stdin:
        msg = json.loads(raw)
        method = msg.get("method")
        rid = msg.get("id")
        if method == "module.initialize":
            print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"protocolVersion": "1.0", "acceptedCapabilities": msg["params"]["grantedCapabilities"]}}), flush=True)
        elif method == "module.start":
            print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}}), flush=True)
        elif method == "module.health":
            print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"healthy": True, "status": "healthy", "message": "OK"}}), flush=True)
        elif method == "module.stop":
            print(json.dumps({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}}), flush=True)
            break
    """;

    private static string SettingsWatcherPythonScript() => """
    import json, sys, threading
    state = {"settings": {}, "notifyCount": 0}
    lock = threading.Lock()
    def send(obj):
        with lock:
            print(json.dumps(obj), flush=True)
    for raw in sys.stdin:
        msg = json.loads(raw)
        method = msg.get("method")
        rid = msg.get("id")
        if method == "module.initialize":
            state["settings"] = dict(msg["params"].get("settings", {}))
            send({"jsonrpc": "2.0", "id": rid, "result": {"protocolVersion": "1.0", "acceptedCapabilities": msg["params"]["grantedCapabilities"]}})
        elif method == "module.start":
            send({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}})
        elif method == "module.settings.changed":
            state["settings"] = dict(msg["params"].get("settings", {}))
            state["notifyCount"] += 1
        elif method == "module.command.invoke":
            send({"jsonrpc": "2.0", "id": rid, "result": state})
        elif method == "module.stop":
            send({"jsonrpc": "2.0", "id": rid, "result": {"ok": True}})
            break
    """;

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

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(src, file);
            if (rel.Contains("__pycache__", StringComparison.Ordinal) || rel.EndsWith(".pyc", StringComparison.Ordinal))
            {
                continue;
            }
            string destFile = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            File.Copy(file, destFile, overwrite: true);
        }
    }

    private static void RunPython(string pythonPath, string[] args)
    {
        string exe = OperatingSystem.IsWindows() ? "python" : "python3";
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONPATH"] = pythonPath;
        using Process p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(15000).ShouldBeTrue($"Python exited slowly: {stderr}");
        p.ExitCode.ShouldBe(0, $"Python failed: {stdout}\n{stderr}");
    }

    #endregion
}
