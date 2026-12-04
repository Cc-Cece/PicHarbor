using NSubstitute;
using NSubstitute.ExceptionExtensions;
using PicHarbor.Core.Device;
using PicHarbor.Core.Errors;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Device;

public sealed class DcimEnumeratorTests
{
    [Fact]
    public async Task Walks_directories_and_yields_only_files()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var client = Substitute.For<IPhoneClient>();
        client.ListDirectoryAsync("/DCIM", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["100APPLE"]));
        client.ListDirectoryAsync("/DCIM/100APPLE", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["IMG_1.HEIC", "IMG_2.MOV"]));
        client.GetFileInfoAsync("/DCIM/100APPLE", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(0, null, IsDirectory: true)));
        client.GetFileInfoAsync("/DCIM/100APPLE/IMG_1.HEIC", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(111, DateTimeOffset.UnixEpoch, IsDirectory: false)));
        client.GetFileInfoAsync("/DCIM/100APPLE/IMG_2.MOV", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(222, DateTimeOffset.UnixEpoch, IsDirectory: false)));

        var enumerator = new DcimEnumerator(client);
        var files = new List<RemoteFile>();
        await foreach (RemoteFile file in enumerator.EnumerateAsync(cancellationToken: token))
        {
            files.Add(file);
        }

        files.Count.ShouldBe(2);
        files.ShouldContain(f => f.Path == "/DCIM/100APPLE/IMG_1.HEIC" && f.Size == 111);
        files.ShouldContain(f => f.Path == "/DCIM/100APPLE/IMG_2.MOV" && f.Size == 222);
    }

    [Fact]
    public async Task EnumerateMediaRoots_walks_dcim_before_cplassets_filters_metadata_and_reports_diagnostics()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var client = Substitute.For<IPhoneClient>();
        var t1 = new DateTimeOffset(2025, 1, 10, 0, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);

        client.ListDirectoryAsync("/DCIM", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["100APPLE"]));
        client.GetFileInfoAsync("/DCIM/100APPLE", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(0, null, IsDirectory: true)));
        client.ListDirectoryAsync("/DCIM/100APPLE", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["IMG_1.HEIC"]));
        client.GetFileInfoAsync("/DCIM/100APPLE/IMG_1.HEIC", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(1000, t1, IsDirectory: false)));

        client.ListDirectoryAsync("/PhotoData/CPLAssets", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["group0", ".MISC"]));
        client.GetFileInfoAsync("/PhotoData/CPLAssets/group0", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(0, null, IsDirectory: true)));
        client.GetFileInfoAsync("/PhotoData/CPLAssets/.MISC", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(0, null, IsDirectory: true)));
        client.ListDirectoryAsync("/PhotoData/CPLAssets/group0", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["ABC123.JPG", "cache.ithmb", "index.sqlite"]));
        client.GetFileInfoAsync("/PhotoData/CPLAssets/group0/ABC123.JPG", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(2000, t2, IsDirectory: false)));
        client.GetFileInfoAsync("/PhotoData/CPLAssets/group0/cache.ithmb", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(500, t2, IsDirectory: false)));
        client.GetFileInfoAsync("/PhotoData/CPLAssets/group0/index.sqlite", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(500, t2, IsDirectory: false)));

        client.GetFileInfoAsync("/PhotoData/Sync", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RemoteFileInfo(0, null, IsDirectory: true)));

        var enumerator = new DcimEnumerator(client);
        UsbMediaScanResult result = await enumerator.EnumerateMediaRootsAsync(includeCplAssets: true, cancellationToken: token);

        result.Files.Count.ShouldBe(2);
        result.Files[0].Path.ShouldBe("/DCIM/100APPLE/IMG_1.HEIC");
        result.Files[0].Source.ShouldBe(UsbMediaSource.Dcim);
        result.Files[1].Path.ShouldBe("/PhotoData/CPLAssets/group0/ABC123.JPG");
        result.Files[1].Source.ShouldBe(UsbMediaSource.CplAssets);

        result.Diagnostics.DcimSubfolders.ShouldBe(1);
        result.Diagnostics.DcimFileCount.ShouldBe(1);
        result.Diagnostics.CplAssetsFileCount.ShouldBe(1);
        result.Diagnostics.SyncDirDetected.ShouldBeTrue();
        result.Diagnostics.EarliestModifiedAt.ShouldBe(t1);
        result.Diagnostics.LatestModifiedAt.ShouldBe(t2);
        result.Diagnostics.FormatSummary().ShouldContain("CPLAssets: 1");
        result.Diagnostics.FormatGuidance().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task EnumerateMediaRoots_ignores_missing_cplassets_gracefully()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var client = Substitute.For<IPhoneClient>();
        client.ListDirectoryAsync("/DCIM", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));
        client.ListDirectoryAsync("/PhotoData/CPLAssets", Arg.Any<CancellationToken>())
            .Throws(new DeviceException("Not found"));
        client.GetFileInfoAsync("/PhotoData/Sync", Arg.Any<CancellationToken>())
            .Throws(new DeviceException("Not found"));

        var enumerator = new DcimEnumerator(client);
        UsbMediaScanResult result = await enumerator.EnumerateMediaRootsAsync(includeCplAssets: true, cancellationToken: token);

        result.Files.ShouldBeEmpty();
        result.Diagnostics.DcimFileCount.ShouldBe(0);
        result.Diagnostics.CplAssetsFileCount.ShouldBe(0);
        result.Diagnostics.SyncDirDetected.ShouldBeFalse();
    }
}
