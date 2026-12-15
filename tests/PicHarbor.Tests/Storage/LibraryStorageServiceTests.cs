using System.IO;
using PicHarbor.Core.Storage;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Storage;

public sealed class LibraryStorageServiceTests
{
    [Theory]
    [InlineData("d", "D:")]
    [InlineData("D:", "D:")]
    [InlineData("D:\\", "D:")]
    [InlineData("c", "C:")]
    [InlineData("  e:  ", "E:")]
    public void Normalizes_drive_letter_correctly(string input, string expected)
    {
        LibraryStorageService.NormalizeDriveLetter(input).ShouldBe(expected);
    }

    [Fact]
    [Trait("Platform", "Windows")]
    public void Resolves_system_drive_to_user_pictures()
    {
        string userPictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string? root = Path.GetPathRoot(userPictures);
        if (!string.IsNullOrEmpty(root))
        {
            string systemLetter = LibraryStorageService.NormalizeDriveLetter(root);
            string libraryPath = LibraryStorageService.GetLibraryRootForDrive(systemLetter);
            libraryPath.ShouldBe(Path.Combine(userPictures, "PicHarbor"));
        }
    }

    [Fact]
    [Trait("Platform", "Windows")]
    public void Resolves_data_drive_to_pictures_picharbor()
    {
        string path = LibraryStorageService.GetLibraryRootForDrive("Z:");
        path.ShouldBe(@"Z:\Pictures\PicHarbor");
    }

    [Theory]
    [InlineData("iPhone 15 Pro", "iPhone 15 Pro")]
    [InlineData("Kanbara/iPhone:15", "Kanbara_iPhone_15")]
    [InlineData("Xiaomi 14 <Pro> *test*", "Xiaomi 14 _Pro_ _test_")]
    [InlineData("", "DefaultDevice")]
    [InlineData("   ", "DefaultDevice")]
    [InlineData("...", "DefaultDevice")]
    public void Sanitizes_device_folder_names(string raw, string expected)
    {
        LibraryStorageService.SanitizeDeviceFolderName(raw).ShouldBe(expected);
    }

    [Fact]
    public void Gets_device_folder_path()
    {
        string root = @"D:\Pictures\PicHarbor";
        string devicePath = LibraryStorageService.GetDeviceFolderPath(root, "iPhone 15 Pro");
        devicePath.ShouldBe(Path.Combine(root, "iPhone 15 Pro"));
    }

    [Fact]
    public void Discovers_volumes_without_throwing()
    {
        var volumes = LibraryStorageService.DiscoverVolumes();
        volumes.ShouldNotBeNull();
        if (volumes.Count > 0)
        {
            volumes[0].TotalBytes.ShouldBeGreaterThan(0);
            volumes[0].DisplayText.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Theory]
    [InlineData(@"D:\Pictures\PicHarbor", "D:")]
    [InlineData("d:/CustomPhotos", "D:")]
    [InlineData("  e:  ", "E:")]
    [InlineData(@"\\nas\photos\PicHarbor", "")]
    [InlineData("/mnt/photos", "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Extracts_drive_letter_from_path(string? path, string expected)
    {
        LibraryStorageService.TryGetDriveLetter(path).ShouldBe(expected);
    }

    [Fact]
    public void Startup_archive_prefers_configured_path_over_larger_default_drive()
    {
        var volumes = new[]
        {
            MakeVolume("E:", freeGb: 1000, hasExisting: true),
            MakeVolume("D:", freeGb: 100, hasExisting: false),
            MakeVolume("C:", freeGb: 80, isSystem: true),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            @"D:\Pictures\PicHarbor",
            "D:",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.ArchivePath.ShouldBe(@"D:\Pictures\PicHarbor");
        result.PrimaryDriveLetter.ShouldBe("D:");
        result.SelectedVolume.ShouldNotBeNull();
        result.SelectedVolume!.DriveLetter.ShouldBe("D:");
    }

    [Fact]
    public void Startup_archive_derives_drive_from_configured_destination_path()
    {
        var volumes = new[]
        {
            MakeVolume("E:", freeGb: 1000),
            MakeVolume("D:", freeGb: 100),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            @"D:\MyCustomArchive",
            "E:",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.ArchivePath.ShouldBe(@"D:\MyCustomArchive");
        result.PrimaryDriveLetter.ShouldBe("D:");
        result.SelectedVolume.ShouldNotBeNull();
        result.SelectedVolume!.DriveLetter.ShouldBe("D:");
    }

    [Fact]
    public void Startup_archive_preserves_configured_path_when_drive_is_unavailable()
    {
        var volumes = new[]
        {
            MakeVolume("E:", freeGb: 1000, hasExisting: true),
            MakeVolume("C:", freeGb: 80, isSystem: true),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            @"F:\Pictures\PicHarbor",
            "F:",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.ArchivePath.ShouldBe(@"F:\Pictures\PicHarbor");
        result.PrimaryDriveLetter.ShouldBe("F:");
        result.SelectedVolume.ShouldBeNull();
    }

    [Fact]
    public void Startup_archive_uses_configured_primary_drive_when_destination_path_is_empty()
    {
        var volumes = new[]
        {
            MakeVolume("E:", freeGb: 1000, hasExisting: true),
            MakeVolume("D:", freeGb: 100),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            "",
            "d",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.PrimaryDriveLetter.ShouldBe("D:");
        result.ArchivePath.ShouldBe(LibraryStorageService.GetLibraryRootForDrive("D:"));
        result.SelectedVolume.ShouldNotBeNull();
        result.SelectedVolume!.DriveLetter.ShouldBe("D:");
    }

    [Fact]
    public void Startup_archive_preserves_unc_path_without_drifting()
    {
        var volumes = new[]
        {
            MakeVolume("D:", freeGb: 500),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            @"\\nas\family\PicHarbor",
            "",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.ArchivePath.ShouldBe(@"\\nas\family\PicHarbor");
        result.PrimaryDriveLetter.ShouldBe("");
        result.SelectedVolume.ShouldBeNull();
    }

    [Fact]
    public void Startup_archive_clears_stale_drive_letter_for_unc_path()
    {
        var volumes = new[]
        {
            MakeVolume("D:", freeGb: 500),
        };

        var result = LibraryStorageService.ResolveStartupArchive(
            @"\\nas\family\PicHarbor",
            "D:",
            volumes);

        result.HasConfiguredLocation.ShouldBeTrue();
        result.ArchivePath.ShouldBe(@"\\nas\family\PicHarbor");
        result.PrimaryDriveLetter.ShouldBe("");
        result.SelectedVolume.ShouldBeNull();
    }

    [Fact]
    public void Startup_archive_refresh_preserves_initial_default_and_runtime_custom_path()
    {
        var initialVolumes = new[]
        {
            MakeVolume("D:", freeGb: 200),
            MakeVolume("C:", freeGb: 80, isSystem: true),
        };

        // 1. Fresh install selects default volume and reports HasConfiguredLocation == false so caller can persist it.
        var initial = LibraryStorageService.ResolveStartupArchive("", "", initialVolumes);
        initial.HasConfiguredLocation.ShouldBeFalse();
        initial.PrimaryDriveLetter.ShouldBe("D:");
        initial.SelectedVolume.ShouldNotBeNull();

        // 2. Subsequent refresh with another larger volume keeps the resolved path without re-persisting.
        var laterVolumes = new[]
        {
            MakeVolume("E:", freeGb: 1000, hasExisting: true),
            MakeVolume("D:", freeGb: 200),
            MakeVolume("C:", freeGb: 80, isSystem: true),
        };
        var refreshedDefault = LibraryStorageService.ResolveStartupArchive(
            initial.ArchivePath,
            initial.PrimaryDriveLetter,
            laterVolumes);
        refreshedDefault.HasConfiguredLocation.ShouldBeTrue();
        refreshedDefault.ArchivePath.ShouldBe(initial.ArchivePath);
        refreshedDefault.PrimaryDriveLetter.ShouldBe("D:");
        refreshedDefault.SelectedVolume!.DriveLetter.ShouldBe("D:");

        // 3. After user picks a custom path on E: (while PrimaryDriveLetter was still D:), refresh preserves custom path.
        var refreshedCustom = LibraryStorageService.ResolveStartupArchive(
            @"E:\MyCustomArchive",
            initial.PrimaryDriveLetter,
            laterVolumes);
        refreshedCustom.HasConfiguredLocation.ShouldBeTrue();
        refreshedCustom.ArchivePath.ShouldBe(@"E:\MyCustomArchive");
        refreshedCustom.PrimaryDriveLetter.ShouldBe("E:");
        refreshedCustom.SelectedVolume!.DriveLetter.ShouldBe("E:");
    }

    [Fact]
    public void Startup_archive_selects_default_volume_when_unconfigured()
    {
        var volumesWithExisting = new[]
        {
            MakeVolume("E:", freeGb: 1000, hasExisting: false),
            MakeVolume("D:", freeGb: 100, hasExisting: true),
            MakeVolume("C:", freeGb: 80, isSystem: true),
        };

        var existingResult = LibraryStorageService.ResolveStartupArchive("", "", volumesWithExisting);
        existingResult.HasConfiguredLocation.ShouldBeFalse();
        existingResult.PrimaryDriveLetter.ShouldBe("D:");
        existingResult.SelectedVolume.ShouldNotBeNull();
        existingResult.SelectedVolume!.DriveLetter.ShouldBe("D:");

        var volumesWithoutExisting = new[]
        {
            MakeVolume("C:", freeGb: 500, isSystem: true),
            MakeVolume("E:", freeGb: 200, isSystem: false),
            MakeVolume("D:", freeGb: 10, isSystem: false),
        };

        var nonSystemResult = LibraryStorageService.ResolveStartupArchive("", "", volumesWithoutExisting);
        nonSystemResult.HasConfiguredLocation.ShouldBeFalse();
        nonSystemResult.PrimaryDriveLetter.ShouldBe("E:");
        nonSystemResult.SelectedVolume.ShouldNotBeNull();
        nonSystemResult.SelectedVolume!.DriveLetter.ShouldBe("E:");
    }

    private static LibraryVolumeInfo MakeVolume(
        string driveLetter,
        long freeGb,
        bool hasExisting = false,
        bool isSystem = false)
    {
        long freeBytes = freeGb * 1024L * 1024L * 1024L;
        return new LibraryVolumeInfo(
            driveLetter,
            "Disk",
            $@"{driveLetter}\Pictures\PicHarbor",
            freeBytes * 2,
            freeBytes,
            hasExisting,
            isSystem,
            IsActiveTarget: false);
    }
}
