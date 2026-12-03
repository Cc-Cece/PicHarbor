using System.Text.Json;
using System.Xml.Linq;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class DeploymentPackagingTests
{
    [Theory]
    [InlineData("win-x64")]
    [InlineData("osx-arm64")]
    [InlineData("osx-x64")]
    [InlineData("linux-x64")]
    public void PublishProfile_ExistsAndConfiguresSelfContainedSingleFileWithoutTrimming(string rid)
    {
        string repoRoot = FindRepoRoot();
        string profilePath = Path.Combine(
            repoRoot,
            "src",
            "PicHarbor.Server",
            "Properties",
            "PublishProfiles",
            $"{rid}.pubxml");

        File.Exists(profilePath).ShouldBeTrue($"Missing publish profile: {profilePath}");

        XDocument doc = XDocument.Load(profilePath);
        XElement props = doc.Root!.Element("PropertyGroup")!;
        props.Element("TargetFramework")!.Value.ShouldBe("net10.0");
        props.Element("RuntimeIdentifier")!.Value.ShouldBe(rid);
        props.Element("SelfContained")!.Value.ShouldBe("true");
        props.Element("PublishSingleFile")!.Value.ShouldBe("true");
        props.Element("PublishTrimmed")!.Value.ShouldBe("false");
    }

    [Fact]
    public void DockerAndReleaseScripts_ExistAndMeetSecurityRequirements()
    {
        string repoRoot = FindRepoRoot();

        string publishScript = Path.Combine(repoRoot, "scripts", "publish-server.ps1");
        File.Exists(publishScript).ShouldBeTrue();
        string scriptText = File.ReadAllText(publishScript);
        scriptText.ShouldContain("manifest.json");
        scriptText.ShouldContain("SHA256");
        scriptText.ShouldContain("bundle-wwwroot.zip");
        scriptText.ShouldContain("gallery-assets");
        // Release publishes must fail loudly when a login helper is missing
        // (alpha5 silently shipped without the macOS helper zip).
        scriptText.ShouldContain("Login helpers missing");

        string workflowPath = Path.Combine(repoRoot, ".github", "workflows", "server-release.yml");
        File.Exists(workflowPath).ShouldBeTrue();
        string workflowText = File.ReadAllText(workflowPath);
        workflowText.ShouldContain("/api/auth/status");
        workflowText.ShouldContain("<title>PicHarbor</title>");
        workflowText.ShouldContain("package-macos-app.sh");
        workflowText.ShouldContain(".dmg");
        workflowText.ShouldContain("codesign --verify");
        workflowText.ShouldContain("hdiutil attach");
        workflowText.ShouldContain("if-no-files-found: error");
        workflowText.ShouldContain("PicHarborLoginHelper-macos.dmg");
        workflowText.ShouldContain("/api/google-photos/login-helper");
        workflowText.ShouldContain("import rich, requests, six, gpmc");

        string pyManifestPath = Path.Combine(repoRoot, "python-runtime.manifest.json");
        File.Exists(pyManifestPath).ShouldBeTrue();
        using JsonDocument pyManifest = JsonDocument.Parse(File.ReadAllText(pyManifestPath));
        string[] manifestPackages = pyManifest.RootElement
            .GetProperty("packages")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();
        manifestPackages.ShouldContain(p => p.StartsWith("rich==", StringComparison.OrdinalIgnoreCase));
        manifestPackages.ShouldContain(p => p.StartsWith("requests==", StringComparison.OrdinalIgnoreCase));
        manifestPackages.ShouldContain(p => p.StartsWith("six==", StringComparison.OrdinalIgnoreCase));
        manifestPackages.ShouldContain(p => p.StartsWith("charset-normalizer==", StringComparison.OrdinalIgnoreCase));

        // Verify every third-party wheel pinned in Windows python_runtime.VERSION.txt is present in python-runtime.manifest.json
        string winVersionTxt = Path.Combine(repoRoot, "src", "PicHarbor.Core", "GooglePhotos", "python_runtime.VERSION.txt");
        File.Exists(winVersionTxt).ShouldBeTrue();
        var expectedPinned = File.ReadAllLines(winVersionTxt)
            .SkipWhile(l => !l.StartsWith("Third-party wheels:", StringComparison.Ordinal))
            .Skip(1)
            .TakeWhile(l => !string.IsNullOrWhiteSpace(l))
            .Select(l =>
            {
                string[] parts = l.Trim().Split('-');
                return $"{parts[0].Replace('_', '-')}=={parts[1]}";
            })
            .ToArray();
        expectedPinned.Length.ShouldBeGreaterThan(0);
        foreach (string pkg in expectedPinned)
        {
            manifestPackages.ShouldContain(p => string.Equals(p, pkg, StringComparison.OrdinalIgnoreCase),
                $"python-runtime.manifest.json missing pinned package '{pkg}' from python_runtime.VERSION.txt");
        }

        string fetchPyPath = Path.Combine(repoRoot, "tools", "fetch_python_runtime.py");
        File.Exists(fetchPyPath).ShouldBeTrue();
        string fetchPyText = File.ReadAllText(fetchPyPath);
        fetchPyText.ShouldContain("RID_PIP_PLATFORMS");
        fetchPyText.ShouldContain("site-packages");
        fetchPyText.ShouldContain("install_packages");

        string macHelperBuild = Path.Combine(repoRoot, "tools", "login-helper", "macos", "build.sh");
        File.Exists(macHelperBuild).ShouldBeTrue();
        string macHelperText = File.ReadAllText(macHelperBuild);
        macHelperText.ShouldContain("PicHarborLoginHelper-macos.dmg");
        macHelperText.ShouldContain("hdiutil create");
        macHelperText.ShouldContain("PicHarbor-mac-1024.png");
        // One DMG must serve Apple Silicon and Intel Macs alike.
        macHelperText.ShouldContain("lipo -create");
        macHelperText.ShouldContain("for arch in arm64 x86_64");
        macHelperText.ShouldContain("${arch}-apple-macosx11.0");

        string macHelperPlist = Path.Combine(repoRoot, "tools", "login-helper", "macos", "Info.plist");
        File.Exists(macHelperPlist).ShouldBeTrue();
        string macHelperPlistText = File.ReadAllText(macHelperPlist);
        macHelperPlistText.ShouldContain("CFBundleSupportedPlatforms");
        macHelperPlistText.ShouldContain("<string>11.0</string>");

        string macAppScript = Path.Combine(repoRoot, "scripts", "package-macos-app.sh");
        File.Exists(macAppScript).ShouldBeTrue();
        string macAppText = File.ReadAllText(macAppScript);
        macAppText.ShouldContain("PicHarbor.app");
        macAppText.ShouldContain("codesign --force --deep --sign -");
        macAppText.ShouldContain("AppIcon.icns");
        macAppText.ShouldContain("picharbor-launcher");
        macAppText.ShouldContain("osascript");
        macAppText.ShouldContain("PicHarbor Server 已在运行");
        macAppText.ShouldContain("打开管理页面");
        macAppText.ShouldContain("重启服务");
        macAppText.ShouldContain("停止服务");
        macAppText.ShouldContain("取消");
        macAppText.ShouldContain("--restart");
        macAppText.ShouldContain("--stop");
        macAppText.ShouldContain("PORT_ARGS");
        macAppText.ShouldNotContain("PORT=\"${PICHARBOR_PORT:-5080}\"");
        macAppText.ShouldContain("hdiutil create");
        macAppText.ShouldContain("/Applications");
        // LaunchServices on macOS 15 rejects bundles without
        // CFBundleSupportedPlatforms (-10825) at registration time.
        macAppText.ShouldContain("CFBundleSupportedPlatforms");
        // Padded 824-of-1024 icon master keeps the app the same visual
        // size as neighboring macOS apps.
        macAppText.ShouldContain("PicHarbor-mac-1024.png");

        string dockerfilePath = Path.Combine(repoRoot, "Dockerfile");
        File.Exists(dockerfilePath).ShouldBeTrue();
        string dockerfile = File.ReadAllText(dockerfilePath);
        dockerfile.ShouldContain("FROM mcr.microsoft.com/dotnet/sdk:10.0");
        dockerfile.ShouldContain("FROM mcr.microsoft.com/dotnet/aspnet:10.0");
        dockerfile.ShouldContain("USER app");
        dockerfile.ShouldContain("HEALTHCHECK");
        dockerfile.ShouldContain("/api/health");
        dockerfile.ShouldContain("libheif1");
        dockerfile.ShouldContain("ffmpeg");
        dockerfile.ShouldContain("fetch_python_runtime.py");
        dockerfile.ShouldContain("python3-pip");
        dockerfile.ShouldContain("PicHarbor__DataDir=/data/config");
        dockerfile.ShouldContain("VOLUME");

        string noticesPath = Path.Combine(repoRoot, "THIRD_PARTY_NOTICES.md");
        File.Exists(noticesPath).ShouldBeTrue();
        string notices = File.ReadAllText(noticesPath);
        notices.ShouldContain("libheif");
        notices.ShouldContain("libde265");
        notices.ShouldContain("FFmpeg");

        string composePath = Path.Combine(repoRoot, "docker-compose.yml");
        File.Exists(composePath).ShouldBeTrue();
        string compose = File.ReadAllText(composePath);
        compose.ShouldContain("PicHarbor__BindMode: server");
        compose.ShouldContain("PICHARBOR_PASSWORD_HASH");
        compose.ShouldContain("restart: unless-stopped");
        compose.ShouldContain("picharbor_archive:/data/archive");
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
}
