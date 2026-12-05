using Microsoft.Data.Sqlite;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Search;
using Xunit;

namespace PicHarbor.Tests.Search;

public sealed class ArchiveRepositoryTests : IDisposable
{
    private readonly string tempDir;

    public ArchiveRepositoryTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), $"gas-repo-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempDir))
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Best effort cleanup in test teardown
            }
        }
    }

    [Fact]
    public async Task GetStatsAsync_ReturnsCorrectAggregates()
    {
        using (var journal = TransferJournal.Open(tempDir))
        {
            journal.UpsertDevice("test-udid-123", "iPhone 15", "iPhone16,1", DateTimeOffset.UtcNow);

            var remoteFile1 = new RemoteFile("/DCIM/100APPLE/IMG_0001.JPG", 1024, DateTimeOffset.UtcNow);
            var remoteFile2 = new RemoteFile("/DCIM/100APPLE/IMG_0002.MOV", 2048, DateTimeOffset.UtcNow);

            journal.EnsurePending(remoteFile1);
            journal.EnsurePending(remoteFile2);

            journal.MarkDone(remoteFile1.Path, remoteFile1.Size, "2026-09/IMG_0001.JPG", MediaMetadata.Empty, DateTimeOffset.UtcNow);
            journal.MarkDone(remoteFile2.Path, remoteFile2.Size, "2026-09/IMG_0002.MOV", MediaMetadata.Empty, DateTimeOffset.UtcNow);
        }

        ArchiveSummaryStats stats = await ArchiveRepository.GetStatsAsync(tempDir, TestContext.Current.CancellationToken);

        Assert.Equal(2, stats.TotalFiles);
        Assert.Equal(3072, stats.TotalBytes);
        Assert.Equal(1, stats.PhotosCount);
        Assert.Equal(1, stats.VideosCount);
        Assert.Single(stats.Devices);
        Assert.Equal("iPhone 15", stats.Devices[0].Name);
    }

    [Fact]
    public async Task SearchAsync_ReturnsFilteredHits()
    {
        using (var journal = TransferJournal.Open(tempDir))
        {
            var remoteFile = new RemoteFile("/DCIM/100APPLE/IMG_0001.JPG", 1024, DateTimeOffset.UtcNow);
            journal.EnsurePending(remoteFile);
            journal.MarkDone(remoteFile.Path, remoteFile.Size, "2026-09/IMG_0001.JPG", MediaMetadata.Empty, DateTimeOffset.UtcNow);
        }

        IReadOnlyList<MediaSearchHit> hits = await ArchiveRepository.SearchAsync(
            tempDir,
            new MediaSearchCriteria(Type: MediaType.Photo),
            TestContext.Current.CancellationToken);

        Assert.Single(hits);
        Assert.Equal("2026-09/IMG_0001.JPG", hits[0].RelativePath);
    }

    [Fact]
    public async Task GetStatsAsync_AccountingClosure_HoldsWithLivePhotosScreenshotsAndSidecars()
    {
        using (var journal = TransferJournal.Open(tempDir))
        {
            var now = DateTimeOffset.UtcNow;
            var entries = new (string Src, long Size, string Dest)[]
            {
                // 2 standalone photos
                ("/DCIM/100APPLE/IMG_0001.HEIC", 1000, "2026/2026-09/IMG_0001.HEIC"),
                ("/DCIM/100APPLE/IMG_0002.JPG", 1200, "2026/2026-09/IMG_0002.JPG"),
                // 2 Live Photo pairs (2 stills + 2 motion clips)
                ("/DCIM/100APPLE/IMG_0010.HEIC", 1500, "2026/2026-09/IMG_0010.HEIC"),
                ("/DCIM/100APPLE/IMG_0010.MOV", 3000, "2026/2026-09/IMG_0010.MOV"),
                ("/DCIM/100APPLE/IMG_0011.JPG", 1400, "2026/2026-09/IMG_0011.JPG"),
                ("/DCIM/100APPLE/IMG_0011.MOV", 2800, "2026/2026-09/IMG_0011.MOV"),
                // 1 standalone video
                ("/DCIM/100APPLE/VID_0020.MP4", 5000, "2026/2026-09/VID_0020.MP4"),
                // 2 screenshots
                ("/DCIM/100APPLE/IMG_0030.PNG", 800, "2026/2026-09/IMG_0030.PNG"),
                ("/DCIM/100APPLE/IMG_0031.PNG", 900, "2026/2026-09/IMG_0031.PNG"),
                // 2 sidecars (.AAE)
                ("/DCIM/100APPLE/IMG_0001.AAE", 200, "2026/2026-09/IMG_0001.AAE"),
                ("/DCIM/100APPLE/IMG_0010.AAE", 250, "2026/2026-09/IMG_0010.AAE"),
            };

            foreach (var (src, size, dest) in entries)
            {
                var rf = new RemoteFile(src, size, now);
                journal.EnsurePending(rf);
                journal.MarkDone(src, size, dest, MediaMetadata.Empty, now);
            }
        }

        ArchiveSummaryStats stats = await ArchiveRepository.GetStatsAsync(tempDir, TestContext.Current.CancellationToken);

        Assert.Equal(2, stats.StandalonePhotosCount);
        Assert.Equal(2, stats.LivePhotosCount);
        Assert.Equal(1, stats.StandaloneVideosCount);
        Assert.Equal(2, stats.LiveMotionVideosCount);
        Assert.Equal(2, stats.ScreenshotsCount);
        Assert.Equal(2, stats.AuxiliaryFilesCount);
        Assert.Equal(2, stats.OtherCount);

        // Accounting closure 1: breakdown sum == media item count (sidecars excluded)
        Assert.Equal(
            stats.ItemCount,
            stats.StandalonePhotosCount + stats.LivePhotosCount + stats.StandaloneVideosCount + stats.ScreenshotsCount);
        Assert.Equal(7, stats.ItemCount);

        // Accounting closure 2: media items + live motion clips + sidecars == total files
        Assert.Equal(
            stats.TotalFiles,
            stats.ItemCount + stats.LiveMotionVideosCount + stats.AuxiliaryFilesCount);
        Assert.Equal(11, stats.TotalFiles);
    }
}
