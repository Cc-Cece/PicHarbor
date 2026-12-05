using System.Text;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Storage;
using PicHarbor.Tests.TestSupport;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Storage;

public sealed class NearDuplicateScannerTests : IDisposable
{
    private readonly TempDirectory tempDir = new();

    public void Dispose() => tempDir.Dispose();

    [Fact]
    public void RecallAndRefine_GroupsNearDuplicates_AndRejectsVisuallyDifferentShots()
    {
        var t0 = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
        ulong baseHash = 0x0F0F_F0F0_1234_5678UL;
        ulong closeHash = baseHash ^ 0b1011UL; // Hamming distance 3 (<= 6)
        ulong farHash = baseHash ^ 0xFFFF_0000UL; // Hamming distance 16 (> 6)

        var candidates = new[]
        {
            new NearDuplicateTestCandidate("/lib", "2026/IMG_001.HEIC", 2_000_000, "sha1", t0, "iPhone 15 Pro", "iPhone", t0, 4032, 3024, baseHash),
            new NearDuplicateTestCandidate("/lib", "2026/IMG_001.JPG", 1_500_000, "sha2", t0.AddSeconds(1), "iPhone 15 Pro", "iPhone", t0.AddMinutes(1), 4032, 3024, closeHash),
            new NearDuplicateTestCandidate("/lib", "2026/IMG_002.HEIC", 2_100_000, "sha3", t0.AddSeconds(1), "iPhone 15 Pro", "iPhone", t0.AddMinutes(2), 4032, 3024, farHash),
        };

        var groups = NearDuplicateScanner.EvaluateCandidates(candidates);

        groups.Count.ShouldBe(1);
        groups[0].Items.Count.ShouldBe(2);
        groups[0].Items.Select(i => i.RelativePath).ShouldContain("2026/IMG_001.HEIC");
        groups[0].Items.Select(i => i.RelativePath).ShouldContain("2026/IMG_001.JPG");
        groups[0].Items.Select(i => i.RelativePath).ShouldNotContain("2026/IMG_002.HEIC");
    }

    [Fact]
    public void SameSecondBurstShots_WithDistinctSubSec_AreNotFalselyGrouped()
    {
        var t0 = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
        ulong burst1 = 0xAAAA_BBBB_CCCC_DDDDUL;
        // Hamming distance 4: would pass normal threshold (<= 6), but fails strict same-second burst threshold (<= 2)
        ulong burst2 = burst1 ^ 0b1111UL;

        var candidates = new[]
        {
            new NearDuplicateTestCandidate("/lib", "2026/BURST_1.HEIC", 2_000_000, "sha1", t0, "iPhone 15 Pro", "iPhone", t0, 4032, 3024, burst1, SubSecTimeOriginal: "120"),
            new NearDuplicateTestCandidate("/lib", "2026/BURST_2.HEIC", 2_050_000, "sha2", t0, "iPhone 15 Pro", "iPhone", t0.AddSeconds(1), 4032, 3024, burst2, SubSecTimeOriginal: "340"),
        };

        var groups = NearDuplicateScanner.EvaluateCandidates(candidates);
        groups.ShouldBeEmpty();
    }

    [Fact]
    public void KeepRecommendation_PrefersOriginalFormat_ThenResolution_ThenLivePair_ThenEarliestArchived()
    {
        var t0 = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);

        // 1. Original format: HEIC beats JPG even if JPG is slightly larger
        var fmtItems = new[]
        {
            MakeItem("2026/a.JPG", "JPG", 3_000_000, 4032, 3024, false, t0),
            MakeItem("2026/a.HEIC", "HEIC", 2_000_000, 4032, 3024, false, t0.AddMinutes(5)),
        };
        NearDuplicateScanner.SelectRecommendedKeeperIndex(fmtItems).ShouldBe(1);

        // 2. Higher resolution beats lower resolution for same format
        var resItems = new[]
        {
            MakeItem("2026/low.HEIC", "HEIC", 1_000_000, 2016, 1512, false, t0),
            MakeItem("2026/high.HEIC", "HEIC", 2_500_000, 4032, 3024, false, t0.AddMinutes(5)),
        };
        NearDuplicateScanner.SelectRecommendedKeeperIndex(resItems).ShouldBe(1);

        // 3. Complete Live Photo pair beats still-only for same format & resolution
        var liveItems = new[]
        {
            MakeItem("2026/still.HEIC", "HEIC", 2_000_000, 4032, 3024, false, t0),
            MakeItem("2026/live.HEIC", "HEIC", 2_000_000, 4032, 3024, true, t0.AddMinutes(5)),
        };
        NearDuplicateScanner.SelectRecommendedKeeperIndex(liveItems).ShouldBe(1);

        // 4. Earliest archived wins when format, resolution, and Live pair tie
        var timeItems = new[]
        {
            MakeItem("2026/later.HEIC", "HEIC", 2_000_000, 4032, 3024, false, t0.AddHours(2)),
            MakeItem("2026/earlier.HEIC", "HEIC", 2_000_000, 4032, 3024, false, t0),
        };
        NearDuplicateScanner.SelectRecommendedKeeperIndex(timeItems).ShouldBe(1);
    }

    [Fact]
    public void RecycleNearDuplicate_MovesTo30DayRecycleBin_AndCanBeRestored()
    {
        string keeperRel = Path.Combine("2026", "IMG_001.HEIC");
        string dupRel = Path.Combine("2026", "IMG_001.JPG");
        string keeperFull = Path.Combine(tempDir.Path, keeperRel);
        string dupFull = Path.Combine(tempDir.Path, dupRel);
        Directory.CreateDirectory(Path.GetDirectoryName(keeperFull)!);

        byte[] keeperBytes = Encoding.UTF8.GetBytes("keeper-heic-bytes");
        byte[] dupBytes = Encoding.UTF8.GetBytes("near-dup-jpg-bytes");
        File.WriteAllBytes(keeperFull, keeperBytes);
        File.WriteAllBytes(dupFull, dupBytes);

        using (var journal = TransferJournal.Open(tempDir.Path))
        {
            var now = DateTimeOffset.UtcNow;
            var rf1 = new RemoteFile("/DCIM/IMG_001.HEIC", keeperBytes.Length, now);
            var rf2 = new RemoteFile("/DCIM/IMG_001.JPG", dupBytes.Length, now);
            journal.EnsurePending(rf1);
            journal.EnsurePending(rf2);
            journal.MarkDone(rf1.Path, rf1.Size, keeperRel, MediaMetadata.Empty, now);
            journal.MarkDone(rf2.Path, rf2.Size, dupRel, MediaMetadata.Empty, now);
        }

        var maintenance = new LibraryMaintenanceService();
        string opId = maintenance.RecycleNearDuplicate(tempDir.Path, dupRel, tempDir.Path, keeperRel, ct: TestContext.Current.CancellationToken);

        File.Exists(keeperFull).ShouldBeTrue();
        File.Exists(dupFull).ShouldBeFalse();

        var catalog = new LibraryCatalog(tempDir.Path);
        var recycled = maintenance.ListRecycled(catalog);
        recycled.ShouldContain(r => r.OperationId == opId && r.RelativePath == dupRel);

        // Restore must bring the exact bytes back
        maintenance.Restore(tempDir.Path, opId);
        File.Exists(dupFull).ShouldBeTrue();
        File.ReadAllBytes(dupFull).ShouldBe(dupBytes);
    }

    private static NearDuplicateItem MakeItem(string relPath, string format, long size, int w, int h, bool hasLive, DateTimeOffset archivedAt) =>
        new(
            Root: "/lib",
            RelativePath: relPath,
            Format: format,
            SizeBytes: size,
            Width: w,
            Height: h,
            DeviceName: "iPhone",
            TakenAt: archivedAt,
            ArchivedAt: archivedAt,
            IsVideo: false,
            HasLiveMotionClip: hasLive,
            PairedMotionRelativePath: hasLive ? Path.ChangeExtension(relPath, ".MOV") : null,
            PairedMotionSizeBytes: hasLive ? 1_000_000 : 0,
            DHash: "0000000000000000",
            IsRecommendedKeep: false);
}
