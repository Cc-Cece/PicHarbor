using System.Security.Cryptography;
using System.Text;
using PicHarbor.Core.Link;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Link;

public sealed class LinkStagingAndPersistenceTests
{
    [Fact]
    public async Task Staging_cleanup_deletes_expired_parts_keeps_fresh_parts_and_unpair_deletes_device_parts()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-staging-test-" + Guid.NewGuid().ToString("N"));
        string stagingDir = Path.Combine(tempRoot, "link-staging");
        string stateDir = Path.Combine(tempRoot, "link-state");
        string archiveDir = Path.Combine(tempRoot, "archive");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(stateDir);
        Directory.CreateDirectory(archiveDir);

        try
        {
            string expiredPart = Path.Combine(stagingDir, "devA-old.part");
            string freshPart = Path.Combine(stagingDir, "devA-fresh.part");
            string otherDeviceFreshPart = Path.Combine(stagingDir, "devB-fresh.part");

            File.WriteAllText(expiredPart, "expired");
            File.SetLastWriteTimeUtc(expiredPart, DateTime.UtcNow.AddDays(-8));
            File.WriteAllText(freshPart, "fresh-a");
            File.SetLastWriteTimeUtc(freshPart, DateTime.UtcNow.AddDays(-2));
            File.WriteAllText(otherDeviceFreshPart, "fresh-b");
            File.SetLastWriteTimeUtc(otherDeviceFreshPart, DateTime.UtcNow.AddDays(-1));

            await using var host = LinkHost.Start(new LinkHostOptions
            {
                ArchiveRoot = archiveDir,
                FixedCode = "123456",
                Beacon = false,
                EphemeralCertificate = true,
                StagingRootOverride = stagingDir,
                StateDirectoryOverride = stateDir,
            });

            // On startup: >7 day expired .part is removed, fresh .part files are kept.
            File.Exists(expiredPart).ShouldBeFalse();
            File.Exists(freshPart).ShouldBeTrue();
            File.Exists(otherDeviceFreshPart).ShouldBeTrue();

            // Pair devA, then remove pairing -> devA's .part is deleted, devB's .part remains.
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var p = ecdsa.ExportParameters(false);
            byte[] x = p.Q.X!;
            byte[] y = p.Q.Y!;
            byte[] point = new byte[65];
            point[0] = 4;
            x.CopyTo(point.AsSpan(33 - x.Length));
            y.CopyTo(point.AsSpan(65 - y.Length));
            var client = new LinkClient("127.0.0.1", host.Port, host.Fingerprint);
            await client.PairAsync("devA", "Device A", "123456", Convert.ToBase64String(point), TestContext.Current.CancellationToken);

            host.RemovePairing("devA").ShouldBeTrue();
            File.Exists(freshPart).ShouldBeFalse();
            File.Exists(otherDeviceFreshPart).ShouldBeTrue();
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Accepted_offer_and_transfer_snapshot_survive_restart_and_resume_without_reconfirm()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-persist-test-" + Guid.NewGuid().ToString("N"));
        string stagingDir = Path.Combine(tempRoot, "link-staging");
        string stateDir = Path.Combine(tempRoot, "link-state");
        string archiveDir = Path.Combine(tempRoot, "archive");
        Directory.CreateDirectory(stagingDir);
        Directory.CreateDirectory(stateDir);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var p = ecdsa.ExportParameters(false);
            byte[] x = p.Q.X!;
            byte[] y = p.Q.Y!;
            byte[] point = new byte[65];
            point[0] = 4;
            x.CopyTo(point.AsSpan(33 - x.Length));
            y.CopyTo(point.AsSpan(65 - y.Length));

            byte[] img1 = Encoding.UTF8.GetBytes("restart-photo-1");
            byte[] img2 = Encoding.UTF8.GetBytes("restart-photo-2");
            string sha1 = Convert.ToHexStringLower(SHA256.HashData(img1));
            string sha2 = Convert.ToHexStringLower(SHA256.HashData(img2));
            object[] manifestItems =
            [
                new { id = "p1", name = "IMG_0001.jpg", size = img1.Length, created = 1_700_000_001L, sha256 = sha1 },
                new { id = "p2", name = "IMG_0002.jpg", size = img2.Length, created = 1_700_000_002L, sha256 = sha2 },
            ];

            string offerId;
            string originalTransferId;
            DateTimeOffset originalStartedAt;

            // === Host instance 1 ===
            await using (var host1 = LinkHost.Start(new LinkHostOptions
            {
                ArchiveRoot = archiveDir,
                FixedCode = "123456",
                Beacon = false,
                EphemeralCertificate = true,
                StagingRootOverride = stagingDir,
                StateDirectoryOverride = stateDir,
            }))
            {
                var client1 = new LinkClient("127.0.0.1", host1.Port, host1.Fingerprint);
                await client1.PairAsync("phone-restart", "My iPhone", "123456", Convert.ToBase64String(point), ct);
                await client1.HelloAsync("RESTARTARCH01", "ios", true, ct);
                offerId = await client1.OfferAsync(2, ct);
                host1.AcceptOffer(offerId, "phone-restart").ShouldBeTrue();

                using (var m1 = await client1.ManifestAsync("iPhone", manifestItems, ct))
                {
                    m1.RootElement.GetProperty("need").GetArrayLength().ShouldBe(2);
                }

                await client1.UploadAsync("p1", "IMG_0001.jpg", img1, 1_700_000_001L, ct);
                originalTransferId = host1.ActiveTransfer!.TransferId;
                originalStartedAt = host1.ActiveTransfer.StartedAt;
                File.Exists(Path.Combine(stateDir, "active-transfer.json")).ShouldBeTrue();
            }

            // === Host instance 2 (simulated restart) ===
            await using (var host2 = LinkHost.Start(new LinkHostOptions
            {
                ArchiveRoot = archiveDir,
                FixedCode = "123456",
                Beacon = false,
                EphemeralCertificate = true,
                StagingRootOverride = stagingDir,
                StateDirectoryOverride = stateDir,
            }))
            {
                // UploadAllowed restored to true; ActiveTransfer restored as Interrupted.
                host2.IsUploadAllowed("phone-restart").ShouldBeTrue();
                var restored = host2.ActiveTransfer;
                restored.ShouldNotBeNull();
                restored.TransferId.ShouldBe(originalTransferId);
                restored.StartedAt.ShouldBe(originalStartedAt);
                restored.State.ShouldBe(LinkTransferState.Interrupted);
                restored.IsRunning.ShouldBeFalse();
                restored.IsCompleted.ShouldBeFalse();
                restored.PlannedCount.ShouldBe(2);
                restored.CopiedCount.ShouldBe(1);
                restored.BytesTransferred.ShouldBe(img1.Length);

                // Phone reconnects with normal session auth and sends manifest directly (no PC re-confirm!).
                var client2 = new LinkClient("127.0.0.1", host2.Port, host2.Fingerprint);
                await client2.SessionAsync("phone-restart", ecdsa, ct);
                await client2.HelloAsync("RESTARTARCH01", "ios", true, ct);

                using (var m2 = await client2.ManifestAsync("iPhone", manifestItems, ct))
                {
                    m2.RootElement.GetProperty("have").GetArrayLength().ShouldBe(1);
                    m2.RootElement.GetProperty("need").GetArrayLength().ShouldBe(1);
                }

                host2.ActiveTransfer!.State.ShouldBe(LinkTransferState.Resuming);
                host2.ActiveTransfer.IsRunning.ShouldBeTrue();
                host2.ActiveTransfer.SkippedCount.ShouldBe(1);

                await client2.UploadAsync("p2", "IMG_0002.jpg", img2, 1_700_000_002L, ct);
                (host2.ActiveTransfer.CopiedCount + host2.ActiveTransfer.SkippedCount).ShouldBe(2);

                // Finish clears persisted file.
                await client2.FinishAsync(offerId, success: true, error: null, ct);
                host2.ActiveTransfer.State.ShouldBe(LinkTransferState.Completed);
                File.Exists(Path.Combine(stateDir, "active-transfer.json")).ShouldBeFalse();
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch (IOException) { }
        }
    }
}
