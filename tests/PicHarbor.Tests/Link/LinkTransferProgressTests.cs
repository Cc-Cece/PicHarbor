using System.Security.Cryptography;
using System.Text;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Link;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Link;

public sealed class LinkTransferProgressTests
{
    [Fact]
    public async Task Run1_interrupt_then_Run2_resume_unifies_progress_595_of_714_without_resetting_or_marking_completed()
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-link-prog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Seed 2 existing files in archive (representing have=2 on run1) plus 438 more by run2.
            using (var seed = TransferJournal.Open(root))
            {
                seed.BindDevice("IPHONE714");
                for (int i = 0; i < 2; i++)
                {
                    byte[] data = Encoding.UTF8.GetBytes($"pre-existing-{i}");
                    string rel = $"2026/01/PRE_{i:D4}.jpg";
                    string full = Path.Combine(root, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllBytes(full, data);
                    string sha = Convert.ToHexStringLower(SHA256.HashData(data));
                    var remote = new PicHarbor.Core.Device.RemoteFile($"link/IPHONE714/pre-{i}/PRE_{i:D4}.jpg", data.Length, DateTimeOffset.UtcNow);
                    seed.EnsurePending(remote);
                    seed.MarkDone(remote.Path, remote.Size, rel, new PicHarbor.Core.Organize.MediaMetadata(null, null, null, null, null), DateTimeOffset.UtcNow, sha);
                }
            }

            await using var host = LinkHost.Start(new LinkHostOptions
            {
                ArchiveRoot = root,
                FixedCode = "123456",
                Beacon = false,
                EphemeralCertificate = true,
            });

            var ct = TestContext.Current.CancellationToken;
            var (client, _) = await PairPhoneAsync(host, "iphone-714", "iPhone 16 Pro", "IPHONE714", ct);

            // Build 714-item manifest (first 2 already in archive -> have=2).
            var allItems = new object[714];
            var allPayloads = new byte[714][];
            for (int i = 0; i < 714; i++)
            {
                byte[] data = i < 2
                    ? Encoding.UTF8.GetBytes($"pre-existing-{i}")
                    : Encoding.UTF8.GetBytes($"photo-payload-{i:D4}");
                allPayloads[i] = data;
                string sha = Convert.ToHexStringLower(SHA256.HashData(data));
                allItems[i] = new
                {
                    id = $"item{i:D4}",
                    name = $"IMG_{i:D4}.jpg",
                    size = data.Length,
                    created = 1_700_000_000L + i,
                    sha256 = sha,
                };
            }

            // === Run 1 ===
            string offer1 = await client.OfferAsync(714, ct);
            host.AcceptOffer(offer1, "iphone-714").ShouldBeTrue();
            string originalTransferId = host.ActiveTransfer!.TransferId;
            host.ActiveTransfer.State.ShouldBe(LinkTransferState.Running);

            using (var m1 = await client.ManifestAsync("iPhone 16 Pro", allItems, ct))
            {
                m1.RootElement.GetProperty("have").GetArrayLength().ShouldBe(2);
                m1.RootElement.GetProperty("need").GetArrayLength().ShouldBe(712);
            }

            host.ActiveTransfer!.PlannedCount.ShouldBe(714);
            host.ActiveTransfer.SkippedCount.ShouldBe(2);

            // Copy 290 files in Run 1.
            for (int i = 2; i < 292; i++)
            {
                await client.UploadAsync($"item{i:D4}", $"IMG_{i:D4}.jpg", allPayloads[i], 1_700_000_000L + i, ct);
            }

            host.ActiveTransfer.CopiedCount.ShouldBe(290);
            host.ActiveTransfer.SkippedCount.ShouldBe(2);

            // Interrupt Run 1 without finish.
            host.MarkTransferInterrupted("iphone-714");
            var interrupted = host.ActiveTransfer!;
            interrupted.State.ShouldBe(LinkTransferState.Interrupted);
            interrupted.IsRunning.ShouldBeFalse();
            interrupted.IsCompleted.ShouldBeFalse();
            interrupted.IsFailed.ShouldBeFalse();
            interrupted.CopiedCount.ShouldBe(290);
            interrupted.SkippedCount.ShouldBe(2);
            interrupted.PlannedCount.ShouldBe(714);

            // Simulate 148 additional files already present in archive before Run 2 (so Run 2 manifest sees have=440).
            using (var seed2 = TransferJournal.Open(root))
            {
                seed2.BindDevice("IPHONE714");
                for (int i = 292; i < 440; i++)
                {
                    byte[] data = allPayloads[i];
                    string rel = $"2026/01/EXISTING_{i:D4}.jpg";
                    string full = Path.Combine(root, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    File.WriteAllBytes(full, data);
                    string sha = Convert.ToHexStringLower(SHA256.HashData(data));
                    var remote = new PicHarbor.Core.Device.RemoteFile($"link/IPHONE714/item{i:D4}/IMG_{i:D4}.jpg", data.Length, DateTimeOffset.UtcNow);
                    seed2.EnsurePending(remote);
                    seed2.MarkDone(remote.Path, remote.Size, rel, new PicHarbor.Core.Organize.MediaMetadata(null, null, null, null, null), DateTimeOffset.UtcNow, sha);
                }
            }

            // === Run 2: reconnect and re-accept offer ===
            string offer2 = await client.OfferAsync(714, ct);
            host.AcceptOffer(offer2, "iphone-714").ShouldBeTrue();
            var resumed = host.ActiveTransfer!;
            resumed.TransferId.ShouldBe(originalTransferId);
            resumed.State.ShouldBe(LinkTransferState.Resuming);
            resumed.IsRunning.ShouldBeTrue();
            resumed.CopiedCount.ShouldBe(290); // Not reset before manifest arrives
            resumed.SkippedCount.ShouldBe(2);

            // Run 2 manifest reports have=440.
            using (var m2 = await client.ManifestAsync("iPhone 16 Pro", allItems, ct))
            {
                m2.RootElement.GetProperty("have").GetArrayLength().ShouldBe(440);
                m2.RootElement.GetProperty("need").GetArrayLength().ShouldBe(274);
            }

            host.ActiveTransfer!.SkippedCount.ShouldBe(440);
            host.ActiveTransfer.CopiedCount.ShouldBe(0);
            host.ActiveTransfer.PlannedCount.ShouldBe(714);

            // Subsequent smaller manifest batch (have=10) must NOT regress SkippedCount.
            using (var mSmall = await client.ManifestAsync("iPhone 16 Pro", allItems.Take(10).ToArray(), ct))
            {
                mSmall.RootElement.GetProperty("have").GetArrayLength().ShouldBe(10);
            }
            host.ActiveTransfer.SkippedCount.ShouldBe(440);

            // Copy 154 files in Run 2 (+ 1 more -> 155, or 154 + 440 + 1 failed = 595/714).
            for (int i = 440; i < 440 + 154; i++)
            {
                await client.UploadAsync($"item{i:D4}", $"IMG_{i:D4}.jpg", allPayloads[i], 1_700_000_000L + i, ct);
            }

            // Verify 594/714 after 154 copied + 440 already on PC, and 595/714 with 1 more item completed.
            var mid = host.ActiveTransfer!;
            mid.State.ShouldBe(LinkTransferState.Resuming);
            mid.CopiedCount.ShouldBe(154);
            mid.SkippedCount.ShouldBe(440);
            mid.FailedCount.ShouldBe(0);
            (mid.CopiedCount + mid.SkippedCount + mid.FailedCount).ShouldBe(594);
            mid.PlannedCount.ShouldBe(714);

            await client.UploadAsync("item0594", "IMG_0594.jpg", allPayloads[594], 1_700_000_594L, ct);
            var at595 = host.ActiveTransfer!;
            (at595.CopiedCount + at595.SkippedCount + at595.FailedCount).ShouldBe(595);
            at595.PlannedCount.ShouldBe(714);

            // Finish success -> Completed.
            await client.FinishAsync(offer2, success: true, error: null, ct);
            var done = host.ActiveTransfer!;
            done.State.ShouldBe(LinkTransferState.Completed);
            done.IsCompleted.ShouldBeTrue();
            done.IsRunning.ShouldBeFalse();
            done.IsFailed.ShouldBeFalse();
            (done.CopiedCount + done.SkippedCount + done.FailedCount).ShouldBe(595);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Finish_failed_and_pc_stop_preserve_cumulative_counts()
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-link-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var host = LinkHost.Start(new LinkHostOptions
            {
                ArchiveRoot = root,
                FixedCode = "123456",
                Beacon = false,
                EphemeralCertificate = true,
            });
            var ct = TestContext.Current.CancellationToken;
            var (client, _) = await PairPhoneAsync(host, "phone-stop", "Test Phone", "ARCHSTOP01", ct);

            // Case 1: finish with success=false -> Failed, counts preserved.
            string offer1 = await client.OfferAsync(5, ct);
            host.AcceptOffer(offer1, "phone-stop").ShouldBeTrue();
            await client.UploadAsync("a1", "IMG_1.jpg", "photo-1"u8.ToArray(), 1_700_000_001, ct);
            await client.FinishAsync(offer1, success: false, error: "disk read error", ct);

            var failedSnap = host.ActiveTransfer!;
            failedSnap.State.ShouldBe(LinkTransferState.Failed);
            failedSnap.IsFailed.ShouldBeTrue();
            failedSnap.IsCompleted.ShouldBeFalse();
            failedSnap.CopiedCount.ShouldBe(1);
            failedSnap.PlannedCount.ShouldBe(5);

            // Case 2: PC stops active transfer -> Stopped, counts preserved.
            string offer2 = await client.OfferAsync(3, ct);
            host.AcceptOffer(offer2, "phone-stop").ShouldBeTrue();
            await client.UploadAsync("a2", "IMG_2.jpg", "photo-2"u8.ToArray(), 1_700_000_002, ct);
            host.StopTransfer("phone-stop");

            var stoppedSnap = host.ActiveTransfer!;
            stoppedSnap.State.ShouldBe(LinkTransferState.Stopped);
            stoppedSnap.IsRunning.ShouldBeFalse();
            stoppedSnap.IsCompleted.ShouldBeFalse();
            stoppedSnap.CopiedCount.ShouldBe(1);
            stoppedSnap.PlannedCount.ShouldBe(3);
            host.IsUploadAllowed("phone-stop").ShouldBeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static async Task<(LinkClient Client, ECDsa Key)> PairPhoneAsync(
        LinkHost host,
        string deviceId,
        string name,
        string archiveId,
        CancellationToken ct)
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(false);
        byte[] x = p.Q.X!;
        byte[] y = p.Q.Y!;
        byte[] point = new byte[65];
        point[0] = 4;
        x.CopyTo(point.AsSpan(33 - x.Length));
        y.CopyTo(point.AsSpan(65 - y.Length));
        var client = new LinkClient("127.0.0.1", host.Port, host.Fingerprint);
        await client.PairAsync(deviceId, name, "123456", Convert.ToBase64String(point), ct);
        await client.HelloAsync(archiveId, "ios", true, ct);
        return (client, ecdsa);
    }
}
