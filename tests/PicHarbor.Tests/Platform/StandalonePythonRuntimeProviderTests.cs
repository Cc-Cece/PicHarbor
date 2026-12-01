using System.Security.Cryptography;
using PicHarbor.Core.Platform;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Platform;

public sealed class StandalonePythonRuntimeProviderTests
{
    [Fact]
    public void Manifest_ParsesAllFourTargetRids()
    {
        string manifestPath = FindRepoFile("python-runtime.manifest.json");
        PythonRuntimeManifest manifest = PythonRuntimeManifest.LoadFromFile(manifestPath);

        manifest.ReleaseTag.ShouldNotBeNullOrWhiteSpace();
        manifest.PythonVersion.ShouldNotBeNullOrWhiteSpace();

        foreach (string rid in new[] { "win-x64", "linux-x64", "osx-arm64", "osx-x64" })
        {
            manifest.TryGetEntry(rid, out PythonRuntimeEntry? entry).ShouldBeTrue();
            entry.ShouldNotBeNull();
            entry!.Sha256.Length.ShouldBe(64);
            entry.RelativeExecutablePath.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void VerifyArchiveSha256_AcceptsMatchingAndRejectsTamperedArchive()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"picharbor-py-test-{Guid.NewGuid():N}.tar.gz");
        try
        {
            byte[] payload = "fixture-python-archive-bytes"u8.ToArray();
            File.WriteAllBytes(tempFile, payload);
            string expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

            PythonRuntimeManifest.VerifyArchiveSha256(tempFile, expectedHash).ShouldBeTrue();
            PythonRuntimeManifest.VerifyArchiveSha256(tempFile, new string('0', 64)).ShouldBeFalse();
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void EnsureRuntime_ThrowsStableErrorWhenMissing_AndResolvesPreLaidOutFixture()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"picharbor-py-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string expectedSha = new string('a', 64);
            PythonRuntimeManifest manifest = PythonRuntimeManifest.Parse($$"""
            {
              "releaseTag": "20250212",
              "pythonVersion": "3.12.9",
              "runtimes": {
                "linux-x64": {
                  "platform": "linux",
                  "fileName": "fixture.tar.gz",
                  "url": "https://example.invalid/fixture.tar.gz",
                  "sha256": "{{expectedSha}}",
                  "relativeExecutablePath": "python/bin/python3"
                }
              }
            }
            """);

            var provider = new StandalonePythonRuntimeProvider(
                runtimeIdentifier: "linux-x64",
                platformName: "linux",
                manifest: manifest,
                defaultRuntimeBaseDir: tempRoot);

            // Missing runtime throws PYTHON_RUNTIME_MISSING (no PATH fallback).
            PythonRuntimeException missing = Should.Throw<PythonRuntimeException>(() => provider.EnsureRuntime());
            missing.ErrorCode.ShouldBe("PYTHON_RUNTIME_MISSING");

            // Lay out fixture runtime + matching marker.
            string ridDir = Path.Combine(tempRoot, "linux-x64");
            string exePath = Path.Combine(ridDir, "python", "bin", "python3");
            Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);
            File.WriteAllText(exePath, "#!/bin/sh\n");
            File.WriteAllText(Path.Combine(ridDir, StandalonePythonRuntimeProvider.Sha256MarkerFileName), expectedSha);

            PythonRuntimeDescriptor descriptor = provider.EnsureRuntime();
            descriptor.ExecutablePath.ShouldBe(Path.GetFullPath(exePath));
            descriptor.RuntimeIdentifier.ShouldBe("linux-x64");
            descriptor.IsIsolatedRuntime.ShouldBeTrue();

            // Tampered SHA marker -> PYTHON_RUNTIME_HASH_MISMATCH.
            File.WriteAllText(Path.Combine(ridDir, StandalonePythonRuntimeProvider.Sha256MarkerFileName), new string('f', 64));
            PythonRuntimeException mismatch = Should.Throw<PythonRuntimeException>(() => provider.EnsureRuntime());
            mismatch.ErrorCode.ShouldBe("PYTHON_RUNTIME_HASH_MISMATCH");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [Trait("Platform", "Windows")]
    public void WindowsDefaultPythonRuntimeProvider_RemainsWindowsEmbedded()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        PlatformServices.ResetDefaults();
        PlatformServices.PythonRuntime.ShouldBeOfType<WindowsEmbeddedPythonRuntimeProvider>();
    }

    private static string FindRepoFile(string fileName)
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException($"Could not locate '{fileName}' walking up from '{AppContext.BaseDirectory}'.");
    }
}
