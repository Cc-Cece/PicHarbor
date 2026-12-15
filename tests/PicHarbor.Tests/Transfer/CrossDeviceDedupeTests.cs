using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Transfer;
using PicHarbor.Tests.TestSupport;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Transfer;

public sealed class CrossDeviceDedupeTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly TempDirectory destination = new();

    public void Dispose() => destination.Dispose();

    [Fact]
    public void HasCompletedHash_CrossDeviceMode_MatchesOtherDevice_AndRequiresFileOnDisk()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("cross-device-shared-photo-bytes");
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string relPath = Path.Combine("2026", "2026-09", "IMG_1001.HEIC");
        string fullPath = Path.Combine(destination.Path, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, bytes);

        using var journal = TransferJournal.Open(destination.Path);
        journal.BindDevice("device-A");
        var rf = new RemoteFile("/DCIM/100APPLE/IMG_1001.HEIC", bytes.Length, DateTimeOffset.UtcNow);
        journal.EnsurePending(rf);
        journal.MarkDone(rf.Path, rf.Size, relPath, MediaMetadata.Empty, DateTimeOffset.UtcNow, sha);

        // Switch to device B
        journal.BindDevice("device-B");
        journal.HasCompletedHash(sha, destination.Path, crossDevice: false).ShouldBeFalse();
        journal.HasCompletedHash(sha, destination.Path, crossDevice: true).ShouldBeTrue();

        // Removing physical file makes cross-device hit false
        File.Delete(fullPath);
        journal.HasCompletedHash(sha, destination.Path, crossDevice: true).ShouldBeFalse();
    }

    [Fact]
    public async Task FileCopier_CrossDeviceIdenticalContent_SkipsWithoutWritingSecondFile_AndMarksExternal()
    {
        byte[] content = Encoding.UTF8.GetBytes("identical-cross-device-payload-12345");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero));
        var meta = new EmptyMetadataExtractor();
        var organizer = new DateFolderOrganizer();

        // Device A backs up the photo first
        var clientA = Substitute.For<IMediaSourceClient>();
        clientA.Device.Returns(new DeviceInfo("device-A", "Phone A", "iPhone16,1", "18.0"));
        clientA.OpenReadAsync("/DCIM/100APPLE/IMG_500.HEIC", Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(content)));

        using (var journalA = TransferJournal.Open(destination.Path))
        using (var copierA = new FileCopier(clientA, journalA, organizer, meta, destination.Path, OrganizeScheme.YearMonth, clock, verifyHash: true))
        {
            var fileA = new RemoteFile("/DCIM/100APPLE/IMG_500.HEIC", content.Length, clock.GetUtcNow());
            CopyResult resA = await copierA.CopyAsync(fileA, Token);
            resA.Status.ShouldBe(CopyStatus.Copied);
        }

        // Device B attempts to back up byte-identical content under a different filename
        var clientB = Substitute.For<IMediaSourceClient>();
        clientB.Device.Returns(new DeviceInfo("device-B", "Phone B", "Pixel 9", "15"));
        clientB.OpenReadAsync("/DCIM/Camera/PXL_500.HEIC", Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(content)));

        using (var journalB = TransferJournal.Open(destination.Path))
        using (var copierB = new FileCopier(clientB, journalB, organizer, meta, destination.Path, OrganizeScheme.YearMonth, clock, verifyHash: true))
        {
            var fileB = new RemoteFile("/DCIM/Camera/PXL_500.HEIC", content.Length, clock.GetUtcNow());
            CopyResult resB = await copierB.CopyAsync(fileB, Token);

            resB.Status.ShouldBe(CopyStatus.Skipped);
            resB.RelativeDestPath.ShouldBeNull();
        }

        // Only 1 physical media file should exist in the archive (no duplicate written, no leftover .partial)
        string[] archivedFiles = Directory.GetFiles(destination.Path, "*.HEIC", SearchOption.AllDirectories);
        archivedFiles.Length.ShouldBe(1);
        Directory.GetFiles(destination.Path, "*.partial", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task FileCopier_CrossDeviceSameNameDifferentContent_PreservesCollisionSuffixWithoutOverwriting()
    {
        byte[] contentA = Encoding.UTF8.GetBytes("device-A-unique-photo-content");
        byte[] contentB = Encoding.UTF8.GetBytes("device-B-different-photo-content");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero));
        var meta = new EmptyMetadataExtractor();
        var organizer = new DateFolderOrganizer();

        var clientA = Substitute.For<IMediaSourceClient>();
        clientA.Device.Returns(new DeviceInfo("device-A", "Phone A", "iPhone16,1", "18.0"));
        clientA.OpenReadAsync("/DCIM/100APPLE/IMG_777.JPG", Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(contentA)));

        using (var journalA = TransferJournal.Open(destination.Path))
        using (var copierA = new FileCopier(clientA, journalA, organizer, meta, destination.Path, OrganizeScheme.YearMonth, clock, verifyHash: true))
        {
            var fileA = new RemoteFile("/DCIM/100APPLE/IMG_777.JPG", contentA.Length, clock.GetUtcNow());
            CopyResult resA = await copierA.CopyAsync(fileA, Token);
            resA.Status.ShouldBe(CopyStatus.Copied);
            resA.RelativeDestPath.ShouldBe(Path.Combine("2026", "2026-09", "IMG_777.JPG"));
        }

        var clientB = Substitute.For<IMediaSourceClient>();
        clientB.Device.Returns(new DeviceInfo("device-B", "Phone B", "Pixel 9", "15"));
        clientB.OpenReadAsync("/DCIM/Camera/IMG_777.JPG", Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<Stream>(new MemoryStream(contentB)));

        using (var journalB = TransferJournal.Open(destination.Path))
        using (var copierB = new FileCopier(clientB, journalB, organizer, meta, destination.Path, OrganizeScheme.YearMonth, clock, verifyHash: true))
        {
            var fileB = new RemoteFile("/DCIM/Camera/IMG_777.JPG", contentB.Length, clock.GetUtcNow());
            CopyResult resB = await copierB.CopyAsync(fileB, Token);

            resB.Status.ShouldBe(CopyStatus.Copied);
            resB.RelativeDestPath.ShouldBe(Path.Combine("2026", "2026-09", "IMG_777_2.JPG"));
        }

        File.ReadAllBytes(Path.Combine(destination.Path, "2026", "2026-09", "IMG_777.JPG")).ShouldBe(contentA);
        File.ReadAllBytes(Path.Combine(destination.Path, "2026", "2026-09", "IMG_777_2.JPG")).ShouldBe(contentB);
    }
}
