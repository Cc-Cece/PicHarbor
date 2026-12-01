using Microsoft.Extensions.Time.Testing;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Core.Android;
using PicHarbor.Core.Organize;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.AndroidBackup;

public sealed class AndroidBackupScopePlannerTests
{
    private static readonly IStringLocalizer Localizer = FallbackStringLocalizer.Instance;

    [Fact]
    public void DefaultPresets_contains_expected_four_albums()
    {
        AndroidBackupScopePlanner.DefaultPresets.Count.ShouldBe(4);
        AndroidBackupScopePlanner.DefaultPresets.Select(p => p.RemotePath).ShouldBe(
        [
            "/DCIM/Camera",
            "/Pictures/Screenshots",
            "/Pictures/WeiXin",
            "/Download",
        ]);
        AndroidBackupScopePlanner.DefaultPresets.Where(p => p.DefaultChecked).Count().ShouldBe(2);
    }

    [Theory]
    [InlineData("/DCIM/Camera", "camera")]
    [InlineData("/Pictures/Screenshots/", "screenshots")]
    [InlineData("/Pictures/ScreenCapture", "screenshots")]
    [InlineData("/Pictures/WeiXin", "wechat")]
    [InlineData("/Pictures/WeChat", "wechat")]
    [InlineData("/Download", "download")]
    [InlineData("/DCIM/Raw", "raw")]
    [InlineData("/Custom/Vacation", "")]
    public void ClassifyAlbumKind_maps_known_paths(string path, string expected)
    {
        AndroidBackupScopePlanner.ClassifyAlbumKind(path).ShouldBe(expected);
    }

    [Fact]
    public void ComputeCheckedStatesForScopeMode_handles_all_four_modes()
    {
        var albums = new List<AndroidAlbumState>
        {
            new("/DCIM/Camera", "Camera", IsChecked: false),
            new("/Pictures/Screenshots", "Screenshots", IsChecked: false),
            new("/Pictures/WeiXin", "WeChat", IsChecked: false),
            new("/Download", "Download", IsChecked: false),
        };

        AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(AndroidBackupScopeSelectionMode.Default, albums)
            .ShouldBe([true, true, false, false]);

        AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(AndroidBackupScopeSelectionMode.All, albums)
            .ShouldBe([true, true, true, true]);

        // DateRange falls back to Camera/Screenshots when nothing is checked.
        AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(AndroidBackupScopeSelectionMode.DateRange, albums)
            .ShouldBe([true, true, false, false]);

        // DateRange preserves existing selection if at least one album is already checked.
        var customChecked = new List<AndroidAlbumState>
        {
            new("/DCIM/Camera", "Camera", IsChecked: false),
            new("/Pictures/WeiXin", "WeChat", IsChecked: true),
        };
        AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(AndroidBackupScopeSelectionMode.DateRange, customChecked)
            .ShouldBe([false, true]);

        // Advanced leaves selection untouched.
        AndroidBackupScopePlanner.ComputeCheckedStatesForScopeMode(AndroidBackupScopeSelectionMode.Advanced, customChecked)
            .ShouldBe([false, true]);
    }

    [Fact]
    public void MergeScannedAlbums_preserves_previously_checked_paths_and_localizes_known_names()
    {
        var discovered = new List<AndroidAlbumItem>
        {
            new("RawCamera", "/DCIM/Camera", 120, 500_000_000, IsDefaultSelected: true, Category: "camera"),
            new("WeChat", "/Pictures/WeiXin", 42, 80_000_000, IsDefaultSelected: false, Category: "social"),
            new("Trip", "/Pictures/Trip", 15, 30_000_000, IsDefaultSelected: false, Category: "other"),
        };

        var previouslyChecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "/Pictures/WeiXin" };

        IReadOnlyList<AndroidScannedAlbumPlan> merged =
            AndroidBackupScopePlanner.MergeScannedAlbums(discovered, previouslyChecked, Localizer);

        merged.Count.ShouldBe(3);
        merged[0].IsChecked.ShouldBeTrue();
        merged[0].DisplayName.ShouldContain("Camera");
        merged[1].IsChecked.ShouldBeTrue();
        merged[1].ListedFileCount.ShouldBe(42);
        merged[2].IsChecked.ShouldBeFalse();
        merged[2].DisplayName.ShouldBe("Trip");
    }

    [Fact]
    public void TryNormalizeCustomAlbumPath_normalizes_and_rejects_duplicates()
    {
        string[] existing = ["/DCIM/Camera", "/Download"];

        AndroidBackupScopePlanner.TryNormalizeCustomAlbumPath("Pictures/Drone", existing, out string norm, out string name)
            .ShouldBeTrue();
        norm.ShouldBe("/Pictures/Drone");
        name.ShouldBe("📁 Drone");

        AndroidBackupScopePlanner.TryNormalizeCustomAlbumPath("/dcim/camera", existing, out _, out _)
            .ShouldBeFalse();

        AndroidBackupScopePlanner.TryNormalizeCustomAlbumPath("   ", existing, out _, out _)
            .ShouldBeFalse();
    }

    [Fact]
    public void BuildScopeSummary_covers_empty_all_truncated_and_date_range()
    {
        var noneInput = new AndroidBackupScopeSummaryInput(
            [new("/DCIM/Camera", "📷 相机胶卷 (Camera)", IsChecked: false)],
            IsDateRange: false,
            DateFrom: null,
            DateTo: null,
            IncludePhotos: true,
            IncludeVideos: true,
            IgnoreSmallImages: true,
            MinFileSizeKb: 100);
        AndroidBackupScopePlanner.BuildScopeSummary(noneInput, Localizer).ShouldContain("未勾选任何相册");

        var dateRangeInput = new AndroidBackupScopeSummaryInput(
            [
                new("/DCIM/Camera", "📷 相机胶卷 (Camera)", IsChecked: true),
                new("/Pictures/Screenshots", "📱 屏幕截图 (Screenshots)", IsChecked: true),
                new("/Pictures/WeiXin", "💬 微信相册 (WeChat)", IsChecked: true),
                new("/Download", "📥 下载内容 (Download)", IsChecked: false),
            ],
            IsDateRange: true,
            DateFrom: new DateTime(2026, 1, 1),
            DateTo: new DateTime(2026, 3, 31),
            IncludePhotos: true,
            IncludeVideos: false,
            IgnoreSmallImages: true,
            MinFileSizeKb: 250);
        string summary = AndroidBackupScopePlanner.BuildScopeSummary(dateRangeInput, Localizer);
        summary.ShouldContain("2026-01-01");
        summary.ShouldContain("2026-03-31");
        summary.ShouldContain("等 3 个相册");
        summary.ShouldContain("仅照片");
        summary.ShouldContain("250 KB");
    }

    [Fact]
    public void ComputeDatePreset_uses_injected_time_provider()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        clock.SetLocalTimeZone(TimeZoneInfo.Utc);

        var (from30, to30) = AndroidBackupScopePlanner.ComputeDatePreset(AndroidDatePreset.Last30Days, clock);
        from30.ShouldBe(new DateTime(2026, 5, 16));
        to30.ShouldBe(new DateTime(2026, 6, 15));

        var (fromYear, toYear) = AndroidBackupScopePlanner.ComputeDatePreset(AndroidDatePreset.ThisYear, clock);
        fromYear.ShouldBe(new DateTime(2026, 1, 1));
        toYear.ShouldBe(new DateTime(2026, 6, 15));
    }

    [Theory]
    [InlineData("month (YYYY-MM)", OrganizeScheme.Month)]
    [InlineData("year-month (YYYY\\YYYY-MM)", OrganizeScheme.YearMonth)]
    [InlineData("year (YYYY)", OrganizeScheme.Year)]
    [InlineData("flat", OrganizeScheme.Flat)]
    [InlineData("unknown", OrganizeScheme.Month)]
    public void ParseSchemeToken_maps_expected_scheme(string token, OrganizeScheme expected)
    {
        AndroidBackupScopePlanner.ParseSchemeToken(token).ShouldBe(expected);
    }

    [Fact]
    public void BuildDeviceUid_prefers_device_id_over_host()
    {
        AndroidBackupScopePlanner.BuildDeviceUid("PH-1234", "192.168.1.5").ShouldBe("android:PH-1234");
        AndroidBackupScopePlanner.BuildDeviceUid("", "192.168.1.5").ShouldBe("android:192.168.1.5");
    }
}
