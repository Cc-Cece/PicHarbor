using PicHarbor.Core.Errors;
using PicHarbor.Core.Platform;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Platform;

public sealed class IPhoneUsbPlatformTests
{
    [Fact]
    public void WindowsPlatform_ResolvesTcpLoopbackPort27015()
    {
        var platform = new WindowsIPhoneUsbPlatform();
        UsbmuxdEndpointDescriptor endpoint = platform.ResolveUsbmuxdEndpoint();

        endpoint.Kind.ShouldBe(UsbmuxdEndpointKind.TcpLoopback);
        endpoint.Address.ShouldBe("127.0.0.1");
        endpoint.Port.ShouldBe(WindowsIPhoneUsbPlatform.UsbmuxdPort);
    }

    [Fact]
    public void UnixPlatform_ResolvesDefaultUnixSocketPath()
    {
        var platform = new UnixIPhoneUsbPlatform("linux", getEnv: _ => null, fileExists: _ => false);
        UsbmuxdEndpointDescriptor endpoint = platform.ResolveUsbmuxdEndpoint();

        endpoint.Kind.ShouldBe(UsbmuxdEndpointKind.UnixDomainSocket);
        endpoint.Address.ShouldBe(UnixIPhoneUsbPlatform.DefaultUnixSocketPath);
        endpoint.Port.ShouldBeNull();
    }

    [Theory]
    [InlineData("/tmp/custom-usbmuxd", "/tmp/custom-usbmuxd")]
    [InlineData("UNIX:/run/usbmuxd.sock", "/run/usbmuxd.sock")]
    [InlineData("  unix:/var/run/alt-usbmuxd  ", "/var/run/alt-usbmuxd")]
    public void UnixPlatform_RespectsUsbmuxdSocketAddressEnvOverride(string envValue, string expectedPath)
    {
        var platform = new UnixIPhoneUsbPlatform(
            "macos",
            getEnv: name => name == UnixIPhoneUsbPlatform.SocketEnvVar ? envValue : null,
            fileExists: _ => false);

        UsbmuxdEndpointDescriptor endpoint = platform.ResolveUsbmuxdEndpoint();
        endpoint.Kind.ShouldBe(UsbmuxdEndpointKind.UnixDomainSocket);
        endpoint.Address.ShouldBe(expectedPath);
    }

    [Theory]
    [InlineData("macos", "brew install libimobiledevice usbmuxd")]
    [InlineData("linux", "systemctl start usbmuxd")]
    public async Task UnixPlatform_MissingSocketThrowsActionablePreflightException(string os, string expectedHint)
    {
        var platform = new UnixIPhoneUsbPlatform(os, getEnv: _ => null, fileExists: _ => false);

        PreflightException ex = await Should.ThrowAsync<PreflightException>(
            () => platform.EnsureUsbmuxdReachableAsync(TimeSpan.FromMilliseconds(50)));

        ex.Message.ShouldContain("/var/run/usbmuxd");
        ex.Message.ShouldContain(expectedHint);
    }

    [Fact]
    public void UnixPlatform_GetLibraryCandidates_MacOsPrioritizesCustomDirThenHomebrew()
    {
        string customPath = Path.Combine("/custom/lib", "libimobiledevice-1.0.6.dylib");
        string homebrewArmPath = Path.Combine("/opt/homebrew/lib", "libimobiledevice-1.0.dylib");
        string homebrewIntelPath = Path.Combine("/usr/local/lib", "libimobiledevice.dylib");
        var existing = new HashSet<string>(StringComparer.Ordinal) { customPath, homebrewArmPath, homebrewIntelPath };

        IReadOnlyList<string> candidates = UnixIPhoneUsbPlatform.GetLibraryCandidates(
            "imobiledevice",
            "macos",
            "/custom/lib",
            existing.Contains);

        candidates[0].ShouldBe(customPath);
        candidates[1].ShouldBe(homebrewArmPath);
        candidates[2].ShouldBe(homebrewIntelPath);
        candidates.ShouldContain("libimobiledevice-1.0.6.dylib");
    }

    [Fact]
    public void UnixPlatform_GetLibraryCandidates_LinuxSearchesMultiarchSonames()
    {
        string multiarchPath = Path.Combine("/usr/lib/x86_64-linux-gnu", "libplist-2.0.so.4");
        var existing = new HashSet<string>(StringComparer.Ordinal) { multiarchPath };

        IReadOnlyList<string> candidates = UnixIPhoneUsbPlatform.GetLibraryCandidates(
            "plist",
            "linux",
            customDir: null,
            existing.Contains);

        candidates[0].ShouldBe(multiarchPath);
        candidates.ShouldContain("libplist-2.0.so.4");
        candidates.ShouldContain("libplist.so");
    }

    [Fact]
    public void PlatformServices_SelectsMatchingDefaultIPhoneUsbPlatform()
    {
        PlatformServices.ResetDefaults();
        if (OperatingSystem.IsWindows())
        {
            PlatformServices.IPhoneUsb.ShouldBeOfType<WindowsIPhoneUsbPlatform>();
        }
        else
        {
            PlatformServices.IPhoneUsb.ShouldBeOfType<UnixIPhoneUsbPlatform>();
        }
    }
}
