using System.Security.Cryptography;
using System.Text;
using NSubstitute;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Platform;
using PicHarbor.Core.Preflight;
using PicHarbor.Core.Storage;
using PicHarbor.Tests.TestSupport;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Platform;

public sealed class PlatformServicesTests : IDisposable
{
    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void PassthroughDataProtector_round_trips_bytes_without_encryption()
    {
        var protector = new PassthroughUserDataProtector();
        byte[] payload = Encoding.UTF8.GetBytes("{\"secret\":\"sample\"}");

        protector.IsEncrypted.ShouldBeFalse();
        byte[] protectedBytes = protector.Protect(payload);
        protectedBytes.ShouldBe(payload);
        protector.Unprotect(protectedBytes).ShouldBe(payload);
    }

    [Fact]
    [Trait("Platform", "Windows")]
    public void WindowsDpapiDataProtector_round_trips_and_matches_raw_dpapi()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var protector = new WindowsDpapiDataProtector();
        byte[] payload = Encoding.UTF8.GetBytes("dpapi-compat-payload");

        protector.IsEncrypted.ShouldBeTrue();
        byte[] cipher = protector.Protect(payload);
        cipher.ShouldNotBe(payload);

        // Verify byte-compatibility with legacy ProtectedData.Unprotect calls.
        byte[] rawUnprotected = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
        rawUnprotected.ShouldBe(payload);
        protector.Unprotect(cipher).ShouldBe(payload);
    }

    [Fact]
    public void UnsupportedRecycleBinService_throws_directory_not_found_for_missing_path()
    {
        var service = new UnsupportedRecycleBinService();
        string missing = Path.Combine(temp.Path, "does-not-exist");

        Should.Throw<DirectoryNotFoundException>(() => service.MoveDirectoryToRecycleBin(missing));
    }

    [Fact]
    public void UnsupportedRecycleBinService_throws_platform_not_supported_for_existing_directory()
    {
        var service = new UnsupportedRecycleBinService();
        string dir = Path.Combine(temp.Path, "existing");
        Directory.CreateDirectory(dir);

        Should.Throw<PlatformNotSupportedException>(() => service.MoveDirectoryToRecycleBin(dir));
        Directory.Exists(dir).ShouldBeTrue();
    }

    [Fact]
    public void IPhoneSyncFolderMaintenanceService_delegates_cleanup_to_injected_recycle_bin()
    {
        IRecycleBinService recycleBin = Substitute.For<IRecycleBinService>();
        string dir = Path.Combine(temp.Path, "sync-folder");

        IPhoneSyncFolderMaintenanceService.CleanupToRecycleBin(dir, recycleBin);

        recycleBin.Received(1).MoveDirectoryToRecycleBin(dir);
    }

    [Fact]
    public void UnknownHostPowerProvider_returns_unknown()
    {
        var provider = new UnknownHostPowerProvider();
        provider.GetStatus().ShouldBe(HostPowerStatus.Unknown);
    }

    [Fact]
    public void UnixMachineIdentityProvider_returns_64_char_sha256_hex()
    {
        var provider = new UnixMachineIdentityProvider();
        string hash = provider.GetMachineIdentityHash();

        hash.Length.ShouldBe(64);
        hash.ShouldBe(hash.ToUpperInvariant());
        provider.GetMachineIdentityHash().ShouldBe(hash);
    }

    [Fact]
    public void UnsupportedPythonRuntimeProvider_reports_unsupported_and_throws_with_rid()
    {
        var provider = new UnsupportedPythonRuntimeProvider();

        provider.IsSupported.ShouldBeFalse();
        provider.PlatformName.ShouldNotBeNullOrWhiteSpace();
        provider.RuntimeIdentifier.ShouldContain("-");

        var ex = Should.Throw<PlatformNotSupportedException>(() => provider.EnsureRuntime());
        ex.Message.ShouldContain(provider.RuntimeIdentifier);
    }

    [Fact]
    public void IPythonRuntimeProvider_default_locate_delegates_to_ensure_runtime()
    {
        IPythonRuntimeProvider provider = new FakeStandalonePythonRuntimeProvider(
            "/opt/picharbor/runtime/osx-arm64/bin/python3",
            "/opt/picharbor/runtime/osx-arm64",
            "osx-arm64",
            "macos");

        provider.IsSupported.ShouldBeTrue();
        provider.LocatePythonExecutable().ShouldBe("/opt/picharbor/runtime/osx-arm64/bin/python3");
        PythonRuntimeDescriptor descriptor = provider.EnsureRuntime();
        descriptor.RuntimeIdentifier.ShouldBe("osx-arm64");
        descriptor.PlatformName.ShouldBe("macos");
        descriptor.IsIsolatedRuntime.ShouldBeTrue();
    }

    [Fact]
    public void SanitizeDeviceFolderName_replaces_all_portable_forbidden_characters()
    {
        string sanitized = LibraryStorageService.SanitizeDeviceFolderName("A<B>C:D\"E/F\\G|H?I*J");
        sanitized.ShouldBe("A_B_C_D_E_F_G_H_I_J");
    }

    private sealed class FakeStandalonePythonRuntimeProvider(
        string executablePath,
        string runtimeDirectory,
        string runtimeIdentifier,
        string platformName) : IPythonRuntimeProvider
    {
        public string PlatformName => platformName;
        public string RuntimeIdentifier => runtimeIdentifier;
        public bool IsSupported => true;

        public PythonRuntimeDescriptor EnsureRuntime(string? runtimeRootDirectory = null) =>
            new(executablePath, runtimeRootDirectory ?? runtimeDirectory, runtimeIdentifier, platformName, IsIsolatedRuntime: true);
    }
}
