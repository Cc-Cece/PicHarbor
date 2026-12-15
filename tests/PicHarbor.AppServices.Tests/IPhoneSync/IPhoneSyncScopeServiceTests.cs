using Microsoft.Data.Sqlite;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.IPhoneSync;
using PicHarbor.Core.Device;
using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Scope;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.IPhoneSync;

public sealed class IPhoneSyncScopeServiceTests : IDisposable
{
    private readonly string tempDir;
    private readonly IPhoneSyncScopeService service = new();

    public IPhoneSyncScopeServiceTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-iphone-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildEffectiveSyncFolder_prefers_custom_then_sticky_then_device_model()
    {
        IPhoneSyncScopeService.BuildEffectiveSyncFolder("/archive", "/custom", "StickyPhone", "Renamed")
            .ShouldBe("/custom");
        IPhoneSyncScopeService.BuildEffectiveSyncFolder("/archive", "", "StickyPhone", "Renamed")
            .ShouldBe(Path.Combine("/archive", ".AppleSync", "StickyPhone"));
        IPhoneSyncScopeService.BuildEffectiveSyncFolder("/archive", "", null, "iPhone 15 Pro")
            .ShouldBe(Path.Combine("/archive", ".AppleSync", "iPhone 15 Pro"));
    }

    [Fact]
    public void ApplyDeviceIdentity_preserves_sticky_folder_and_selections_across_device_rename()
    {
        var originalRef = new IPhoneDeviceRef("UDID-001", "Old iPhone");
        using (var journal = TransferJournal.Open(tempDir))
        {
            journal.UpsertIPhoneDevice(originalRef, Path.Combine(tempDir, ".AppleSync", "Old iPhone"), DateTimeOffset.UtcNow, folderName: "Old iPhone");
            journal.AddManualSelection(originalRef, "2026-01/IMG_1.HEIC");
        }

        IPhoneDeviceIdentityResult res = service.ApplyDeviceIdentity(
            tempDir,
            currentUdid: "UDID-001",
            currentModel: "Old iPhone",
            stickyResolvedForCurrentIdentity: false,
            incomingUdid: "UDID-001",
            incomingDisplayName: "New iPhone",
            productType: "iPhone16,1");

        res.Changed.ShouldBeTrue();
        res.UdidChanged.ShouldBeFalse();
        res.DeviceUdid.ShouldBe("UDID-001");
        res.DeviceModel.ShouldBe("New iPhone");
        res.StickyFolderName.ShouldBe("Old iPhone");

        HashSet<string> selections = service.GetManualSelectionPaths(tempDir, new IPhoneDeviceRef("UDID-001", "New iPhone"));
        selections.ShouldContain("2026-01/IMG_1.HEIC");
    }

    [Fact]
    public void ProcessPickedFiles_adds_archived_files_ignores_outside_and_autofills_live_photo_pair()
    {
        SeedArchive(
            ("2026-01/IMG_1001.HEIC", 2000, "2026-01-10T10:00:00Z"),
            ("2026-01/IMG_1001.MOV", 4000, "2026-01-10T10:00:00Z"),
            ("2026-01/IMG_1002.JPG", 1500, "2026-01-11T10:00:00Z"));

        var deviceRef = new IPhoneDeviceRef("UDID-1", "iPhone 15 Pro");
        string heicPath = Path.Combine(tempDir, "2026-01", "IMG_1001.HEIC");
        string outsidePath = Path.Combine(Path.GetTempPath(), "not-in-archive.jpg");

        IPhonePickedFilesOutcome outcome = service.ProcessPickedFiles(
            tempDir,
            deviceRef,
            [heicPath, outsidePath],
            new IPhoneAutoCompleteSettings(LivePhotoPair: true, AaeSidecar: true, RawJpg: false),
            FallbackStringLocalizer.Instance);

        outcome.AddedCount.ShouldBe(1);
        outcome.IgnoredCount.ShouldBe(1);
        outcome.AutoAddedCount.ShouldBe(1);
        outcome.NotificationKey.ShouldBe("MsgPickedWithAutoPairNotice");

        IReadOnlyList<IPhoneManualItem> items = service.LoadManualSelections(tempDir, deviceRef);
        items.Count.ShouldBe(2);
        items.Single(i => i.RelativePath == "2026-01/IMG_1001.HEIC").IsAutofilled.ShouldBeFalse();
        items.Single(i => i.RelativePath == "2026-01/IMG_1001.MOV").IsAutofilled.ShouldBeTrue();
    }

    [Fact]
    public void EstimateScope_counts_photos_videos_and_undated_entries()
    {
        SeedArchive(
            ("2026-01/IMG_1.HEIC", 1000, "2026-01-15T10:00:00Z"),
            ("2026-01/VID_1.MOV", 5000, "2026-01-15T10:00:00Z"),
            ("2026-02/IMG_NO_DATE.JPG", 2000, null));

        var filter = new ScopeFilterSet
        {
            DateFrom = new DateTime(2026, 1, 1),
            DateTo = new DateTime(2026, 1, 31),
            UndatedPolicy = UndatedFilePolicy.Include,
        };

        IPhoneScopeEstimate est = service.EstimateScope(
            tempDir,
            "iPhone 15 Pro",
            IPhoneRestoreScopeMode.All,
            manualPaths: null,
            filter);

        est.TotalCount.ShouldBe(3);
        est.PhotoCount.ShouldBe(2);
        est.VideoCount.ShouldBe(1);
        est.TotalBytes.ShouldBe(8000);
        est.UndatedCandidateCount.ShouldBe(1);
    }

    [Fact]
    public void FormatPreflightMessage_includes_broken_pairs_and_missing_files()
    {
        var result = new PreflightCheckResult(
            IsSuccess: false,
            BrokenLivePhotoPairs: ["2026-01/IMG_1.HEIC"],
            MissingPhysicalFiles: ["2026-01/IMG_GONE.JPG"]);

        string message = IPhoneSyncScopeService.FormatPreflightMessage(result, FallbackStringLocalizer.Instance);
        message.ShouldContain("IMG_1.HEIC");
        message.ShouldContain("IMG_GONE.JPG");
    }

    private void SeedArchive(params (string DestPath, long Size, string? ExifIso)[] entries)
    {
        using var journal = TransferJournal.Open(tempDir);
        foreach (var (destPath, size, exifIso) in entries)
        {
            string full = Path.Combine(tempDir, destPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, new byte[size]);

            var rf = new RemoteFile("/DCIM/" + Path.GetFileName(destPath), size, null);
            journal.EnsurePending(rf);
            var metadata = exifIso is null
                ? MediaMetadata.Empty
                : new MediaMetadata(DateTime.Parse(exifIso), null, null, null, null);
            journal.MarkDone(rf.Path, rf.Size, destPath, metadata, DateTimeOffset.UtcNow);
        }
    }
}
