using System.Security.Cryptography;
using System.Text;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Storage;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Storage;

public sealed class LibraryIncrementalCheckTests
{
    [Fact]
    public async Task Incremental_check_skips_unchanged_files_rehashes_on_mtime_change_and_deep_rehashes_all()
    {
        string root = CreateTempArchive(12, out List<string> files);
        try
        {
            int digestCalls = 0;
            var service = new LibraryMaintenanceService
            {
                DigestOverride = (path, ct) =>
                {
                    Interlocked.Increment(ref digestCalls);
                    return LibraryMaintenanceService.Digest(path, ct: ct);
                }
            };
            var catalog = new LibraryCatalog(root);

            // Round 1: old DB has no verification stamps -> hashes all 12 files and writes stamps.
            var r1 = await service.CheckAsync(catalog, TestContext.Current.CancellationToken);
            r1.Checked.ShouldBe(12);
            r1.Errors.ShouldBeEmpty();
            digestCalls.ShouldBe(12);

            // Round 2: nothing changed -> 0 Digest calls!
            digestCalls = 0;
            var r2 = await service.CheckAsync(catalog, TestContext.Current.CancellationToken);
            r2.Checked.ShouldBe(12);
            r2.Errors.ShouldBeEmpty();
            digestCalls.ShouldBe(0);

            // Touch mtime of 1 file -> only that 1 file triggers Digest.
            File.SetLastWriteTimeUtc(files[0], File.GetLastWriteTimeUtc(files[0]).AddSeconds(5));
            digestCalls = 0;
            var r3 = await service.CheckAsync(catalog, TestContext.Current.CancellationToken);
            r3.Checked.ShouldBe(12);
            r3.Errors.ShouldBeEmpty();
            digestCalls.ShouldBe(1);

            // Deep check forces full recomputation of all 12 files.
            digestCalls = 0;
            var r4 = await service.CheckAsync(catalog, TestContext.Current.CancellationToken, deep: true);
            r4.Checked.ShouldBe(12);
            r4.Errors.ShouldBeEmpty();
            digestCalls.ShouldBe(12);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Recycling_duplicate_still_performs_fresh_hash_reverification_even_when_stamped()
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-inc-dup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            byte[] sameContent = Encoding.UTF8.GetBytes("identical-photo-content-for-recycle-safety");
            string sha = Convert.ToHexStringLower(SHA256.HashData(sameContent));
            string rel1 = Path.Combine("2026", "01", "IMG_0001.jpg");
            string rel2 = Path.Combine("2026", "02", "IMG_0001_copy.jpg");
            string full1 = Path.Combine(root, rel1);
            string full2 = Path.Combine(root, rel2);
            Directory.CreateDirectory(Path.GetDirectoryName(full1)!);
            Directory.CreateDirectory(Path.GetDirectoryName(full2)!);
            File.WriteAllBytes(full1, sameContent);
            File.WriteAllBytes(full2, sameContent);

            using (var journal = TransferJournal.Open(root))
            {
                journal.BindDevice("DEV1");
                var f1 = new RemoteFile("/a/1.jpg", sameContent.Length, DateTimeOffset.UtcNow);
                var f2 = new RemoteFile("/a/2.jpg", sameContent.Length, DateTimeOffset.UtcNow);
                journal.EnsurePending(f1);
                journal.MarkDone(f1.Path, f1.Size, rel1, new MediaMetadata(null, null, null, null, null), DateTimeOffset.UtcNow.AddMinutes(-2), sha);
                journal.EnsurePending(f2);
                journal.MarkDone(f2.Path, f2.Size, rel2, new MediaMetadata(null, null, null, null, null), DateTimeOffset.UtcNow.AddMinutes(-1), sha);

                // Pre-populate valid verification stamps for both files so Phase 1 skips Digest.
                using var cmd = journal.Connection.CreateCommand();
                cmd.CommandText = "UPDATE files SET verified_size=$s1, verified_mtime_ticks=$t1 WHERE dest_path=$p1; UPDATE files SET verified_size=$s2, verified_mtime_ticks=$t2 WHERE dest_path=$p2;";
                cmd.Parameters.AddWithValue("$s1", new FileInfo(full1).Length);
                cmd.Parameters.AddWithValue("$t1", new FileInfo(full1).LastWriteTimeUtc.Ticks);
                cmd.Parameters.AddWithValue("$p1", rel1);
                cmd.Parameters.AddWithValue("$s2", new FileInfo(full2).Length);
                cmd.Parameters.AddWithValue("$t2", new FileInfo(full2).LastWriteTimeUtc.Ticks);
                cmd.Parameters.AddWithValue("$p2", rel2);
                cmd.ExecuteNonQuery();
            }

            var hashedPaths = new List<string>();
            var service = new LibraryMaintenanceService
            {
                DigestOverride = (path, ct) =>
                {
                    lock (hashedPaths) hashedPaths.Add(Path.GetFullPath(path));
                    return LibraryMaintenanceService.Digest(path, ct: ct);
                }
            };

            var result = await service.CheckAsync(new LibraryCatalog(root), TestContext.Current.CancellationToken);
            result.Checked.ShouldBe(2);
            result.Recycled.ShouldBe(1);
            result.Errors.ShouldBeEmpty();
            // Phase 1 skipped both (0 calls); Phase 2 MUST freshly re-hash BOTH keeper and duplicate (2 calls).
            hashedPaths.Count.ShouldBe(2);
            hashedPaths.ShouldContain(Path.GetFullPath(full1));
            hashedPaths.ShouldContain(Path.GetFullPath(full2));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Parallel_check_matches_serial_check_and_reports_byte_weighted_phases()
    {
        string rootSerial = CreateTempArchive(24, out _);
        string rootParallel = CreateTempArchive(24, out _);
        try
        {
            var phases = new List<LibraryCheckPhase>();
            var percents = new List<int>();

            var serialSvc = new LibraryMaintenanceService { MaxDegreeOfParallelismOverride = 1 };
            var parallelSvc = new LibraryMaintenanceService { MaxDegreeOfParallelismOverride = 6 };

            var serialResult = await serialSvc.CheckAsync(new LibraryCatalog(rootSerial), deep: true, onProgress: null, TestContext.Current.CancellationToken);
            var parallelResult = await parallelSvc.CheckAsync(
                new LibraryCatalog(rootParallel),
                deep: true,
                onProgress: p =>
                {
                    lock (phases)
                    {
                        phases.Add(p.Phase);
                        if (p.Phase == LibraryCheckPhase.Verifying) percents.Add(p.Percent);
                    }
                },
                TestContext.Current.CancellationToken);

            parallelResult.Checked.ShouldBe(serialResult.Checked);
            parallelResult.Recycled.ShouldBe(serialResult.Recycled);
            parallelResult.Purged.ShouldBe(serialResult.Purged);
            parallelResult.Errors.Count.ShouldBe(serialResult.Errors.Count);

            phases.ShouldContain(LibraryCheckPhase.Verifying);
            phases.ShouldContain(LibraryCheckPhase.Recycling);
            phases.ShouldContain(LibraryCheckPhase.Purging);
            percents.ShouldContain(100);
        }
        finally
        {
            try { Directory.Delete(rootSerial, true); } catch (IOException) { }
            try { Directory.Delete(rootParallel, true); } catch (IOException) { }
        }
    }

    private static string CreateTempArchive(int count, out List<string> fullPaths)
    {
        string root = Path.Combine(Path.GetTempPath(), "picharbor-inc-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        fullPaths = new List<string>(count);
        using var journal = TransferJournal.Open(root);
        journal.BindDevice("TESTDEV");
        for (int i = 0; i < count; i++)
        {
            byte[] data = Encoding.UTF8.GetBytes($"archive-file-{i:D4}-" + new string('x', (i + 1) * 64));
            string sha = Convert.ToHexStringLower(SHA256.HashData(data));
            string rel = Path.Combine("2026", "01", $"IMG_{i:D4}.jpg");
            string full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
            fullPaths.Add(full);
            var remote = new RemoteFile($"/dcim/IMG_{i:D4}.jpg", data.Length, DateTimeOffset.UtcNow);
            journal.EnsurePending(remote);
            journal.MarkDone(remote.Path, remote.Size, rel, new MediaMetadata(null, null, null, null, null), DateTimeOffset.UtcNow.AddSeconds(i), sha);
        }
        return root;
    }
}
