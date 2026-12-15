using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using PicHarbor.Core.Journal;

namespace PicHarbor.Core.Storage;

/// <summary>Recoverable content-based archive maintenance. External directories are never scanned.</summary>
public sealed class LibraryMaintenanceService
{
    /// <summary>Optional digest override for unit tests verifying incremental skip counts and safety re-hashing.</summary>
    internal Func<string, CancellationToken, string>? DigestOverride { get; init; }

    /// <summary>Optional parallelism override for unit tests comparing serial vs parallel execution.</summary>
    internal int? MaxDegreeOfParallelismOverride { get; init; }

    /// <summary>Lists online recoverable copies without modifying them.</summary>
    public IReadOnlyList<RecycledCopy> ListRecycled(LibraryCatalog catalog)
    {
        var result=new List<RecycledCopy>();
        foreach(var member in catalog.Members.Where(m=>File.Exists(TransferJournal.ResolveDatabasePath(m.Root))))
        {
            using var journal=TransferJournal.OpenReadOnly(member.Root);
            result.AddRange(ReadOperations(journal,"Recycled").Select(o=>new RecycledCopy(member.Root,o.Id,o.Source,o.At)));
        }
        return result.OrderByDescending(c=>c.RecycledAt).ToList();
    }

    /// <summary>Checks included members, recycles identical redundant copies, and conditionally expires old copies.</summary>
    public Task<LibraryCheckResult> CheckAsync(LibraryCatalog catalog, CancellationToken cancellationToken = default, Action<int, int>? onProgress = null, bool deep = false)
        => Task.Run(() => Check(
            catalog,
            deep,
            onProgress is null ? null : p => onProgress(p.ProcessedFiles, p.TotalFiles),
            cancellationToken), cancellationToken);

    /// <summary>Checks included members with byte-weighted, phase-aware progress reporting.</summary>
    public Task<LibraryCheckResult> CheckAsync(LibraryCatalog catalog, bool deep, Action<LibraryCheckProgress>? onProgress, CancellationToken cancellationToken = default)
        => Task.Run(() => Check(catalog, deep, onProgress, cancellationToken), cancellationToken);

    private string ComputeDigest(string path, CancellationToken ct) =>
        DigestOverride is not null ? DigestOverride(path, ct) : Digest(path, ct: ct);

    private LibraryCheckResult Check(LibraryCatalog catalog, bool deep, Action<LibraryCheckProgress>? onProgress, CancellationToken ct)
    {
        var leases = new List<IDisposable>();
        var errors = new List<string>();
        int checkedCount = 0, recycled = 0, purged = 0;
        if(catalog.IsUnincludedCopy) return new(0,0,0,["This copied archive must be explicitly included before maintenance."]);
        try
        {
            var online = catalog.Members.Where(m => Directory.Exists(m.Root)).OrderBy(m => m.StorageId, StringComparer.Ordinal).ToList();
            foreach (var member in online) leases.Add(LibraryWriteCoordinator.Acquire(member.Root));

            var memberEntries = new List<(LibraryMember Member, List<LibraryMedia> Media)>(online.Count);
            int totalFiles = 0;
            long totalBytes = 0;
            foreach (var member in online)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var journal = TransferJournal.Open(member.Root);
                    if(catalog.PendingLayouts.TryGetValue(member.StorageId,out var scheme))
                    {
                        var reorganizer=new PicHarbor.Core.Reorganize.Reorganizer(journal,new(),member.Root);
                        var reorganized=reorganizer.ExecuteWithLease(reorganizer.Plan(scheme),ct);
                        if(reorganized.Failed==0) catalog.CompleteLayout(member.StorageId);
                        else errors.Add("Some files could not be reorganized in "+member.Root);
                    }
                    Recover(journal, member.Root, errors);
                    var memberMedia = journal.ReadLibraryMedia(member.Root)
                        .Where(m => m.State != ReplicaState.Recycled && !IsAuxiliary(m.RelativePath))
                        .ToList();
                    memberEntries.Add((member, memberMedia));
                    totalFiles += memberMedia.Count;
                    foreach (var m in memberMedia) totalBytes += Math.Max(1L, m.Size);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { errors.Add(ex.Message); }
            }

            onProgress?.Invoke(new LibraryCheckProgress(LibraryCheckPhase.Verifying, 0, totalFiles, 0, totalBytes));

            var candidates = new List<LibraryMedia>(totalFiles);
            int maxParallelism = Math.Max(1, MaxDegreeOfParallelismOverride ?? Math.Clamp(Environment.ProcessorCount, 4, 8));
            int processedFiles = 0;
            long processedBytes = 0;
            long lastReportTick = Environment.TickCount64;
            object progressGate = new();

            void ReportVerifyProgress(bool force = false)
            {
                if (onProgress is null) return;
                int pf = Volatile.Read(ref processedFiles);
                long pb = Volatile.Read(ref processedBytes);
                if (!force)
                {
                    long now = Environment.TickCount64;
                    if (pf > 1 && pf < totalFiles && now - Volatile.Read(ref lastReportTick) < 100) return;
                    lock (progressGate)
                    {
                        if (pf > 1 && pf < totalFiles && now - lastReportTick < 100) return;
                        lastReportTick = now;
                    }
                }
                onProgress(new LibraryCheckProgress(LibraryCheckPhase.Verifying, pf, totalFiles, pb, totalBytes));
            }

            foreach (var (member, memberMedia) in memberEntries)
            {
                ct.ThrowIfCancellationRequested();
                if (memberMedia.Count == 0) continue;

                var outcomes = new VerifyOutcome[memberMedia.Count];
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxParallelism,
                    CancellationToken = ct,
                };

                Parallel.For(0, memberMedia.Count, parallelOptions, i =>
                {
                    LibraryMedia media = memberMedia[i];
                    try
                    {
                        string path = ArchivePathResolver.Resolve(member.Root, media.RelativePath);
                        var info = new FileInfo(path);

                        if (!deep
                            && !string.IsNullOrWhiteSpace(media.Sha256)
                            && media.State == ReplicaState.Available
                            && media.VerifiedSize.HasValue
                            && media.VerifiedMtimeTicks.HasValue
                            && info.Exists
                            && info.Length == media.Size
                            && info.Length == media.VerifiedSize.Value
                            && info.LastWriteTimeUtc.Ticks == media.VerifiedMtimeTicks.Value)
                        {
                            outcomes[i] = new VerifyOutcome(VerifyKind.Unchanged, media);
                        }
                        else
                        {
                            string hash;
                            string effectivePath = path;
                            string? movedRelative = null;
                            try
                            {
                                hash = ComputeDigest(effectivePath, ct);
                            }
                            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                            {
                                _ = Directory.GetFileSystemEntries(member.Root);
                                string? moved = FindMoved(member.Root, media, ct);
                                if (moved is null)
                                {
                                    outcomes[i] = new VerifyOutcome(VerifyKind.Missing, media);
                                    goto DoneOne;
                                }
                                movedRelative = moved;
                                effectivePath = ArchivePathResolver.Resolve(member.Root, moved);
                                hash = ComputeDigest(effectivePath, ct);
                            }

                            var verifiedInfo = new FileInfo(effectivePath);
                            long actualSize = verifiedInfo.Length;
                            DateTime actualMtimeUtc = verifiedInfo.LastWriteTimeUtc;
                            if ((media.Sha256 is not null && media.Sha256 != hash) || actualSize != media.Size)
                            {
                                outcomes[i] = new VerifyOutcome(
                                    VerifyKind.Changed,
                                    media,
                                    Hash: hash,
                                    RelativePath: movedRelative ?? media.RelativePath,
                                    ActualSize: actualSize,
                                    MtimeUtc: actualMtimeUtc,
                                    MovedFrom: movedRelative is not null ? media.RelativePath : null);
                            }
                            else
                            {
                                string relative = Path.GetRelativePath(member.Root, effectivePath);
                                outcomes[i] = new VerifyOutcome(
                                    VerifyKind.Verified,
                                    media,
                                    Hash: hash,
                                    RelativePath: relative,
                                    ActualSize: actualSize,
                                    MtimeUtc: actualMtimeUtc,
                                    MovedFrom: movedRelative is not null ? media.RelativePath : null);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        outcomes[i] = new VerifyOutcome(VerifyKind.Error, media, ErrorMessage: ex.Message);
                    }

                DoneOne:
                    Interlocked.Increment(ref processedFiles);
                    Interlocked.Add(ref processedBytes, Math.Max(1L, media.Size));
                    ReportVerifyProgress();
                });

                checkedCount += memberMedia.Count;

                try
                {
                    using var journal = TransferJournal.Open(member.Root);
                    using (var tx = journal.Connection.BeginTransaction())
                    {
                        using var updateVerified = journal.Connection.CreateCommand();
                        updateVerified.Transaction = tx;
                        updateVerified.CommandText = "UPDATE files SET state='done',sha256=$hash,media_id=$hash,replica_state='Available',verified_size=$size,verified_mtime_ticks=$mtime WHERE dest_path=$path AND (sha256 IS NULL OR sha256=$hash); INSERT OR IGNORE INTO media_content VALUES($hash,$size,$hash);";
                        var pHash = updateVerified.Parameters.Add("$hash", SqliteType.Text);
                        var pSize = updateVerified.Parameters.Add("$size", SqliteType.Integer);
                        var pMtime = updateVerified.Parameters.Add("$mtime", SqliteType.Integer);
                        var pPath = updateVerified.Parameters.Add("$path", SqliteType.Text);

                        for (int i = 0; i < outcomes.Length; i++)
                        {
                            VerifyOutcome outcome = outcomes[i];
                            LibraryMedia media = outcome.Media;
                            switch (outcome.Kind)
                            {
                                case VerifyKind.Unchanged:
                                    candidates.Add(media);
                                    break;
                                case VerifyKind.Missing:
                                    SetState(journal, media.RelativePath, ReplicaState.Missing, transaction: tx);
                                    break;
                                case VerifyKind.Changed:
                                    if (outcome.MovedFrom is not null && outcome.RelativePath is not null)
                                    {
                                        MoveReferences(journal, outcome.MovedFrom, outcome.RelativePath, tx);
                                    }
                                    SetState(journal, outcome.RelativePath ?? media.RelativePath, ReplicaState.Changed, media.Sha256, tx);
                                    journal.RecordChangedVersion(outcome.RelativePath ?? media.RelativePath, outcome.Hash!, outcome.ActualSize, outcome.MtimeUtc, tx);
                                    errors.Add($"Content changed: {media.Root}/{media.RelativePath}");
                                    break;
                                case VerifyKind.Verified:
                                    if (outcome.MovedFrom is not null && outcome.RelativePath is not null)
                                    {
                                        MoveReferences(journal, outcome.MovedFrom, outcome.RelativePath, tx);
                                    }
                                    pHash.Value = outcome.Hash!;
                                    pSize.Value = outcome.ActualSize;
                                    pMtime.Value = outcome.MtimeUtc.Ticks;
                                    pPath.Value = outcome.RelativePath!;
                                    updateVerified.ExecuteNonQuery();
                                    candidates.Add(media with
                                    {
                                        Sha256 = outcome.Hash,
                                        MediaId = outcome.Hash!,
                                        RelativePath = outcome.RelativePath!,
                                        State = ReplicaState.Available,
                                        VerifiedSize = outcome.ActualSize,
                                        VerifiedMtimeTicks = outcome.MtimeUtc.Ticks,
                                    });
                                    break;
                                case VerifyKind.Error:
                                    if (!string.IsNullOrEmpty(outcome.ErrorMessage))
                                    {
                                        errors.Add(outcome.ErrorMessage);
                                    }
                                    break;
                            }
                        }
                        tx.Commit();
                    }
                    journal.ConvertManualSelectionReferences();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { errors.Add(ex.Message); }
            }

            ReportVerifyProgress(force: true);

            // Phase 2: Recycling identical redundant copies (mandatory fresh hash re-verification preserved)
            var duplicateGroups = candidates.GroupBy(m => (m.Size, m.Sha256)).Where(g => g.Count() > 1).ToList();
            int totalDuplicateCandidates = duplicateGroups.Sum(g => Math.Max(0, g.Count() - 1));
            long totalDuplicateBytes = duplicateGroups.Sum(g => Math.Max(0, g.Count() - 1) * Math.Max(1L, g.Key.Size));
            int processedDuplicates = 0;
            long processedDuplicateBytes = 0;
            onProgress?.Invoke(new LibraryCheckProgress(LibraryCheckPhase.Recycling, 0, totalDuplicateCandidates, 0, totalDuplicateBytes));

            foreach (var group in duplicateGroups)
            {
                var ordered = group.OrderBy(m=>catalog.IsPreferred(m) ? 0 : 1).ThenBy(m => IsFixed(m.Root) ? 0 : 1).ThenBy(m => m.ArchivedAt)
                    .ThenBy(m => m.StorageId, StringComparer.Ordinal).ThenBy(m => m.RelativePath, StringComparer.Ordinal).ToList();
                var keeper = ordered[0];
                catalog.SetPreferred(keeper);
                foreach (var duplicate in ordered.Skip(1).DistinctBy(m => (m.StorageId, m.RelativePath)))
                {
                    ct.ThrowIfCancellationRequested();
                    if (duplicate.StorageId == keeper.StorageId && duplicate.RelativePath == keeper.RelativePath) continue;
                    try
                    {
                        using (var protectedCopy=TransferJournal.OpenReadOnly(duplicate.Root))
                        using (var restored=protectedCopy.Connection.CreateCommand())
                        {
                            restored.CommandText="SELECT COUNT(*) FROM maintenance_operations WHERE source_path=$path AND state='Restored';";
                            restored.Parameters.AddWithValue("$path",duplicate.RelativePath);
                            if(Convert.ToInt64(restored.ExecuteScalar())>0) continue;
                        }
                        // Freshly re-read both files immediately before moving. Never rely on old cached hashes.
                        string keeperFullPath = ArchivePathResolver.Resolve(keeper.Root, keeper.RelativePath);
                        string duplicateFullPath = ArchivePathResolver.Resolve(duplicate.Root, duplicate.RelativePath);
                        if (ComputeDigest(keeperFullPath, ct) != keeper.Sha256 ||
                            ComputeDigest(duplicateFullPath, ct) != keeper.Sha256) continue;
                        using var journal = TransferJournal.Open(duplicate.Root);
                        string id = Guid.NewGuid().ToString("N");
                        string target = $".picharbor/recycle/{id}/{Path.GetFileName(duplicate.RelativePath)}";
                        using var prepare = journal.Connection.CreateCommand();
                        prepare.CommandText = "INSERT INTO maintenance_operations VALUES($id,'Duplicate','Prepared',$source,$target,$root,$keeper,$hash,$size,$at);";
                        prepare.Parameters.AddWithValue("$id", id); prepare.Parameters.AddWithValue("$source", duplicate.RelativePath);
                        prepare.Parameters.AddWithValue("$target", target); prepare.Parameters.AddWithValue("$root", keeper.Root);
                        prepare.Parameters.AddWithValue("$keeper", keeper.RelativePath); prepare.Parameters.AddWithValue("$hash", keeper.Sha256!);
                        prepare.Parameters.AddWithValue("$size", duplicate.Size); prepare.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                        prepare.ExecuteNonQuery();
                        string destination = ArchivePathResolver.Resolve(duplicate.Root, target);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        File.Move(duplicateFullPath, destination);
                        Complete(journal, id, duplicate.RelativePath); recycled++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { errors.Add(ex.Message); }
                    finally
                    {
                        processedDuplicates++;
                        processedDuplicateBytes += Math.Max(1L, duplicate.Size);
                        onProgress?.Invoke(new LibraryCheckProgress(LibraryCheckPhase.Recycling, processedDuplicates, totalDuplicateCandidates, processedDuplicateBytes, totalDuplicateBytes));
                    }
                }
            }

            // Phase 3: Purging expired recycled copies
            onProgress?.Invoke(new LibraryCheckProgress(LibraryCheckPhase.Purging, 0, online.Count, 0, online.Count));
            int purgedMembers = 0;
            foreach (var member in online)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var journal = TransferJournal.Open(member.Root);
                    purged += Purge(journal, member.Root, catalog, ct, errors);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { errors.Add(ex.Message); }
                purgedMembers++;
                onProgress?.Invoke(new LibraryCheckProgress(LibraryCheckPhase.Purging, purgedMembers, online.Count, purgedMembers, online.Count));
            }

            catalog.ReadMedia(); catalog.Save();
            return new(checkedCount, recycled, purged, errors);
        }
        finally { foreach (var lease in leases.AsEnumerable().Reverse()) lease.Dispose(); }
    }

    private enum VerifyKind { Unchanged, Verified, Missing, Changed, Error }

    private readonly record struct VerifyOutcome(
        VerifyKind Kind,
        LibraryMedia Media,
        string? Hash = null,
        string? RelativePath = null,
        long ActualSize = 0,
        DateTime MtimeUtc = default,
        string? MovedFrom = null,
        string? ErrorMessage = null);

    /// <summary>
    /// Moves a user-confirmed near-duplicate (and optional paired Live Photo motion clip) into the 30-day recycle area.
    /// Never physically deletes user photos directly; all recycled items remain recoverable via <see cref="Restore"/>.
    /// </summary>
    public string RecycleNearDuplicate(
        string root,
        string relativePath,
        string keeperRoot,
        string keeperRelativePath,
        string? pairedMotionRelativePath = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(keeperRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(keeperRelativePath);

        string keeperFullPath = ArchivePathResolver.Resolve(keeperRoot, keeperRelativePath);
        if (!File.Exists(keeperFullPath))
        {
            throw new InvalidOperationException("Keeper file does not exist on disk; refusing to recycle near-duplicate.");
        }

        using var lease = LibraryWriteCoordinator.Acquire(root);
        using var journal = TransferJournal.Open(root);
        string opId = RecycleOneNearDuplicateFile(journal, root, relativePath, keeperRoot, keeperRelativePath, ct);

        if (!string.IsNullOrWhiteSpace(pairedMotionRelativePath))
        {
            string motionFullPath = ArchivePathResolver.Resolve(root, pairedMotionRelativePath);
            if (File.Exists(motionFullPath))
            {
                RecycleOneNearDuplicateFile(journal, root, pairedMotionRelativePath, keeperRoot, keeperRelativePath, ct);
            }
        }

        return opId;
    }

    private static string RecycleOneNearDuplicateFile(
        TransferJournal journal,
        string root,
        string relativePath,
        string keeperRoot,
        string keeperRelativePath,
        CancellationToken ct)
    {
        string sourceFullPath = ArchivePathResolver.Resolve(root, relativePath);
        if (!File.Exists(sourceFullPath))
        {
            throw new FileNotFoundException("Near-duplicate file not found on disk.", sourceFullPath);
        }

        long size = new FileInfo(sourceFullPath).Length;
        string hash = Digest(sourceFullPath, ct: ct);
        string id = Guid.NewGuid().ToString("N");
        string target = $".picharbor/recycle/{id}/{Path.GetFileName(relativePath)}";
        using (var prepare = journal.Connection.CreateCommand())
        {
            prepare.CommandText = "INSERT INTO maintenance_operations VALUES($id,'NearDuplicate','Prepared',$source,$target,$root,$keeper,$hash,$size,$at);";
            prepare.Parameters.AddWithValue("$id", id);
            prepare.Parameters.AddWithValue("$source", relativePath);
            prepare.Parameters.AddWithValue("$target", target);
            prepare.Parameters.AddWithValue("$root", keeperRoot);
            prepare.Parameters.AddWithValue("$keeper", keeperRelativePath);
            prepare.Parameters.AddWithValue("$hash", hash);
            prepare.Parameters.AddWithValue("$size", size);
            prepare.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
            prepare.ExecuteNonQuery();
        }

        string destination = ArchivePathResolver.Resolve(root, target);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(sourceFullPath, destination);
        Complete(journal, id, relativePath);
        return id;
    }

    /// <summary>Restores one recycled duplicate, retaining source history.</summary>
    public void Restore(string root, string operationId)
    {
        using var lease = LibraryWriteCoordinator.Acquire(root);
        using var journal = TransferJournal.Open(root);
        using var cmd = journal.Connection.CreateCommand();
        cmd.CommandText = "SELECT source_path,target_path,sha256 FROM maintenance_operations WHERE operation_id=$id AND state='Recycled';";
        cmd.Parameters.AddWithValue("$id", operationId);
        string source, target, hash;
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidOperationException("No recoverable copy found.");
            source = reader.GetString(0); target = reader.GetString(1); hash = reader.GetString(2);
        }
        string recycled = ArchivePathResolver.Resolve(root, target);
        if (Digest(recycled) != hash) throw new InvalidDataException("The recycled copy failed verification.");
        string original = ArchivePathResolver.Resolve(root, source);
        cmd.CommandText="UPDATE maintenance_operations SET state='Restoring' WHERE operation_id=$id;";
        cmd.ExecuteNonQuery();
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.Move(recycled, original);
        cmd.CommandText = "UPDATE maintenance_operations SET state='Restored' WHERE operation_id=$id; UPDATE files SET replica_state='Available' WHERE dest_path=$source;";
        cmd.Parameters.AddWithValue("$source", source); cmd.ExecuteNonQuery();
    }

    internal static string Digest(string path, Action? progress = null, CancellationToken ct = default)
    {
        var before = new FileInfo(path); long size = before.Length; var modified = before.LastWriteTimeUtc;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[256 * 1024];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hasher.AppendData(buffer.AsSpan(0,read));
            progress?.Invoke();
        }
        string hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        before.Refresh();
        if (before.Length != size || before.LastWriteTimeUtc != modified) throw new IOException("File changed during verification.");
        return hash;
    }

    private static void SetState(TransferJournal journal, string path, ReplicaState state, string? expectedHash = null, SqliteTransaction? transaction = null)
    {
        using var cmd = journal.Connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "UPDATE files SET replica_state=$state WHERE dest_path=$path AND ($expected IS NULL OR sha256=$expected);";
        cmd.Parameters.AddWithValue("$expected",(object?)expectedHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$state", state.ToString()); cmd.Parameters.AddWithValue("$path", path); cmd.ExecuteNonQuery();
    }

    private static void Complete(TransferJournal journal, string id, string source)
    {
        using var transaction = journal.Connection.BeginTransaction();
        using var cmd = journal.Connection.CreateCommand(); cmd.Transaction = transaction;
        cmd.CommandText = "UPDATE maintenance_operations SET state='Recycled' WHERE operation_id=$id; UPDATE files SET replica_state='Recycled' WHERE dest_path=$source;";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$source", source); cmd.ExecuteNonQuery(); transaction.Commit();
    }

    private static void Recover(TransferJournal journal, string root, List<string> errors)
    {
        foreach(var restoring in ReadOperations(journal,"Restoring"))
        {
            string original=ArchivePathResolver.Resolve(root,restoring.Source);
            string recycled=ArchivePathResolver.Resolve(root,restoring.Target);
            if(File.Exists(original) && Digest(original)==restoring.Hash)
            {
                using var completed=journal.Connection.CreateCommand();
                completed.CommandText="UPDATE maintenance_operations SET state='Restored' WHERE operation_id=$id; UPDATE files SET replica_state='Available' WHERE dest_path=$source;";
                completed.Parameters.AddWithValue("$id",restoring.Id);completed.Parameters.AddWithValue("$source",restoring.Source);completed.ExecuteNonQuery();
            }
            else if(File.Exists(recycled) && Digest(recycled)==restoring.Hash) Complete(journal,restoring.Id,restoring.Source);
            else errors.Add("Unresolved restore operation: "+restoring.Id);
        }
        var operations = ReadOperations(journal, "Prepared");
        foreach (var op in operations)
        {
            try
            {
                string target = ArchivePathResolver.Resolve(root, op.Target);
                if (File.Exists(target) && Digest(target) == op.Hash) Complete(journal, op.Id, op.Source);
                else if (File.Exists(ArchivePathResolver.Resolve(root, op.Source)))
                {
                    using var cmd = journal.Connection.CreateCommand(); cmd.CommandText = "UPDATE maintenance_operations SET state='Cancelled' WHERE operation_id=$id;";
                    cmd.Parameters.AddWithValue("$id", op.Id); cmd.ExecuteNonQuery();
                }
                else errors.Add("Unresolved recovery operation: " + op.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
        }
    }

    private sealed record Operation(string Id, string OperationType, string Source, string Target, string KeeperRoot, string Keeper, string Hash, DateTimeOffset At);
    private static List<Operation> ReadOperations(TransferJournal journal, string state)
    {
        using var cmd = journal.Connection.CreateCommand(); cmd.CommandText = "SELECT operation_id,kind,source_path,target_path,keeper_root,keeper_path,sha256,created_at FROM maintenance_operations WHERE state=$state;";
        cmd.Parameters.AddWithValue("$state", state); using var reader = cmd.ExecuteReader(); var result = new List<Operation>();
        while (reader.Read()) result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), DateTimeOffset.Parse(reader.GetString(7))));
        return result;
    }

    private static int Purge(TransferJournal journal, string root, LibraryCatalog catalog,CancellationToken ct, List<string> errors)
    {
        int count = 0;
        foreach (var op in ReadOperations(journal, "Recycled").Where(o => o.At.AddDays(30) <= DateTimeOffset.UtcNow))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (string.Equals(op.OperationType, "NearDuplicate", StringComparison.OrdinalIgnoreCase))
                {
                    string keeperPath = ArchivePathResolver.Resolve(op.KeeperRoot, op.Keeper);
                    if (!File.Exists(keeperPath)) continue;
                }
                else
                {
                    var known=catalog.ReadMedia().Where(m=>m.State==ReplicaState.Available && m.Sha256==op.Hash).ToList();
                    var keeperMedia=known.FirstOrDefault(m=>m.Root==op.KeeperRoot && m.RelativePath==op.Keeper) ?? known.FirstOrDefault();
                    if(keeperMedia is null) continue;
                    string keeper = ArchivePathResolver.Resolve(keeperMedia.Root, keeperMedia.RelativePath);
                    if (!File.Exists(keeper)) continue;
                    using var keeperStream=new FileStream(keeper,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if (Convert.ToHexString(SHA256.HashData(keeperStream)).ToLowerInvariant() != op.Hash) continue;
                }
                string target = ArchivePathResolver.Resolve(root, op.Target);
                if (File.Exists(target) && Digest(target) != op.Hash) continue;
                File.Delete(target);
                using var cmd = journal.Connection.CreateCommand(); cmd.CommandText = "UPDATE maintenance_operations SET state='Purged' WHERE operation_id=$id;";
                cmd.Parameters.AddWithValue("$id", op.Id); cmd.ExecuteNonQuery(); count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
        }
        return count;
    }

    private static bool IsFixed(string root) => new DriveInfo(Path.GetPathRoot(root)!).DriveType == DriveType.Fixed;
    private static bool IsAuxiliary(string path) => path.Split(['/', '\\']).Any(p => p.Equals(".picharbor", StringComparison.OrdinalIgnoreCase) || p.Equals(".AppleSync", StringComparison.OrdinalIgnoreCase) || p.Equals("iPod Photo Cache", StringComparison.OrdinalIgnoreCase));
    private static string? FindMoved(string root, LibraryMedia media, CancellationToken ct)
    {
        if (media.Sha256 is null) return null;
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (string child in Directory.EnumerateDirectories(directory))
                if (!IsAuxiliary(Path.GetRelativePath(root, child)) && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                ct.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, file);
                if (IsAuxiliary(relative)) continue;
                _ = ArchivePathResolver.Resolve(root, relative);
                if (new FileInfo(file).Length == media.Size && Digest(file,ct:ct) == media.Sha256) return relative;
            }
        }
        return null;
    }

    private static void MoveReferences(TransferJournal journal, string oldPath, string newPath, SqliteTransaction? transaction = null)
    {
        journal.UpdatePathReferences(oldPath, newPath, transaction);
    }
}
