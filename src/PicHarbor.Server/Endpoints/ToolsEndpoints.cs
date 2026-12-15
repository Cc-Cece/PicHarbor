using PicHarbor.Core.iPhone;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Reorganize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record ReorganizeToolRequest(string? LibraryId = null, string? Scheme = null);

public sealed record LibraryMaintenanceRequest(string? LibraryId = null, bool Deep = false);

public sealed record RestoreRecycledRequest(string? LibraryId = null, string? OperationId = null);

public sealed record DbPruneToolRequest(string? LibraryId = null, int RetainDays = 90);

public sealed record ExifSyncToolRequest(string? LibraryId = null, bool SyncLastWriteTime = true, bool SyncCreationTime = false);

public sealed record IncludeLibraryRequest(string? LibraryId = null, string? TargetPath = null);

public sealed record SyncFolderMergeRequest(string? OldFolder = null, string? NewFolder = null);

public sealed record SyncFolderCleanupRequest(string? Folder = null);

public sealed record SyncFolderIgnoreRequest(string? LibraryId = null, string? Folder = null);

public sealed record NearDuplicateScanRequest(string? LibraryId = null);

public sealed record NearDuplicateRecycleItemRequest(
    string Root,
    string RelativePath,
    string KeeperRoot,
    string KeeperRelativePath,
    string? PairedMotionRelativePath = null);

public sealed record NearDuplicateRecycleRequest(
    string? LibraryId = null,
    IReadOnlyList<NearDuplicateRecycleItemRequest>? Items = null);

public static class ToolsEndpoints
{
    private const int MaxPreviewItems = 200;

    public static IEndpointRouteBuilder MapToolsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/tools/db-metrics", async (
            string? libraryId,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, libraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            DatabaseMetricsRecord metrics = await ArchiveRepository.GetDatabaseMetricsAsync(root.RootPath).ConfigureAwait(false);
            return Results.Ok(new
            {
                libraryId = root.Id,
                databaseSizeBytes = metrics.DatabaseSizeBytes,
                databaseSizeText = ByteSize.Humanize(metrics.DatabaseSizeBytes),
                walSizeBytes = metrics.WalSizeBytes,
                walSizeText = ByteSize.Humanize(metrics.WalSizeBytes),
                coreFilesCount = metrics.CoreFilesCount,
                historyRecordsCount = metrics.HistoryRecordsCount,
                backupSessionsCount = metrics.BackupSessionsCount
            });
        });

        endpoints.MapPost("/api/tools/reorganize/preview", async (
            ReorganizeToolRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            OrganizeScheme? scheme = OrganizeSchemes.TryParse(body?.Scheme);
            if (!scheme.HasValue)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Valid organize scheme (month, year-month, year, flat) is required.");
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            try
            {
                ReorganizePlan plan = await ArchiveRepository.PreviewReorganizeAsync(root.RootPath, scheme.Value, ct).ConfigureAwait(false);
                return Results.Ok(new
                {
                    libraryId = root.Id,
                    scheme = OrganizeSchemes.ToToken(scheme.Value),
                    moveCount = plan.Moves.Count,
                    alreadyPlaced = plan.AlreadyPlaced,
                    collisions = plan.CollisionsResuffixed,
                    items = plan.Moves.Take(MaxPreviewItems).Select(m => new
                    {
                        sourcePath = m.CurrentDestPath,
                        targetPath = m.TargetDestPath
                    }).ToList()
                });
            }
            catch (InvalidOperationException ex)
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "REORGANIZE_BLOCKED", ex.Message);
            }
        });

        endpoints.MapPost("/api/tools/reorganize/execute", async (
            ReorganizeToolRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            OrganizeScheme? scheme = OrganizeSchemes.TryParse(body?.Scheme);
            if (!scheme.HasValue)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Valid organize scheme (month, year-month, year, flat) is required.");
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            try
            {
                ReorganizeReport report = await Task.Run(() =>
                {
                    if (File.Exists(Path.Combine(root.RootPath, ".picharbor", "library.json")))
                    {
                        return LibraryReorganizer.Execute(root.RootPath, scheme.Value, ct);
                    }

                    using var journal = TransferJournal.Open(root.RootPath);
                    var reorganizer = new Reorganizer(journal, new DateFolderOrganizer(), root.RootPath);
                    return reorganizer.Execute(reorganizer.Plan(scheme.Value), ct);
                }, ct).ConfigureAwait(false);

                return Results.Ok(new
                {
                    libraryId = root.Id,
                    scheme = OrganizeSchemes.ToToken(scheme.Value),
                    moved = report.Moved,
                    alreadyPlaced = report.AlreadyPlaced,
                    collisions = report.CollisionsResuffixed,
                    failed = report.Failed,
                    directoriesRemoved = report.DirectoriesRemoved,
                    pendingMembers = report.PendingMembers
                });
            }
            catch (InvalidOperationException ex)
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "REORGANIZE_BLOCKED", ex.Message);
            }
        });

        endpoints.MapPost("/api/tools/maintenance/check", async (
            LibraryMaintenanceRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            var catalog = new LibraryCatalog(root.RootPath);
            var maintenance = new LibraryMaintenanceService();
            LibraryCheckResult result = await maintenance.CheckAsync(catalog, ct, deep: body?.Deep ?? false).ConfigureAwait(false);
            IReadOnlyList<RecycledCopy> recycled = maintenance.ListRecycled(catalog);

            return Results.Ok(new
            {
                libraryId = root.Id,
                checkedCount = result.Checked,
                recycledCount = result.Recycled,
                purgedCount = result.Purged,
                errors = result.Errors,
                recycledItems = recycled.Select(r => new
                {
                    operationId = r.OperationId,
                    sourcePath = r.RelativePath,
                    recycledAt = r.RecycledAt
                }).ToList()
            });
        });

        endpoints.MapGet("/api/tools/maintenance/recycled", (
            string? libraryId,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, libraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return Results.Ok(new { libraryId = root.Id, items = Array.Empty<object>() });
            }

            var catalog = new LibraryCatalog(root.RootPath);
            IReadOnlyList<RecycledCopy> recycled = new LibraryMaintenanceService().ListRecycled(catalog);
            return Results.Ok(new
            {
                libraryId = root.Id,
                items = recycled.Select(r => new
                {
                    operationId = r.OperationId,
                    sourcePath = r.RelativePath,
                    recycledAt = r.RecycledAt
                }).ToList()
            });
        });

        endpoints.MapPost("/api/tools/maintenance/restore", (
            RestoreRecycledRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.OperationId))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "operationId is required.");
            }

            if (!TryResolveLibrary(registry, body.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            try
            {
                new LibraryMaintenanceService().Restore(root!.RootPath, body.OperationId.Trim());
                return Results.Ok(new { restored = true, operationId = body.OperationId.Trim() });
            }
            catch (InvalidOperationException ex)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "RECYCLED_COPY_NOT_FOUND", ex.Message);
            }
            catch (InvalidDataException ex)
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "RECYCLED_COPY_CORRUPT", ex.Message);
            }
        });

        endpoints.MapPost("/api/tools/db-prune", async (
            DbPruneToolRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            int retainDays = body?.RetainDays ?? -1;
            if (retainDays < 0)
            {
                return Results.Ok(new
                {
                    libraryId = root.Id,
                    retainDays = -1,
                    prunedSessions = 0,
                    prunedRecords = 0
                });
            }

            DateTimeOffset cutoff = retainDays == 0
                ? DateTimeOffset.UtcNow.AddDays(1)
                : DateTimeOffset.UtcNow.AddDays(-Math.Clamp(retainDays, 1, 3650));

            (int prunedSessions, int prunedRecords) = await Task.Run(() =>
            {
                using TransferJournal journal = TransferJournal.Open(root.RootPath);
                var result = journal.PruneRedundantHistory(cutoff);
                journal.VacuumDatabase();
                return result;
            }, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                libraryId = root.Id,
                retainDays,
                prunedSessions,
                prunedRecords
            });
        });

        endpoints.MapPost("/api/tools/db-repair", async (
            LibraryMaintenanceRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            (int scannedCount, int removedGhostCount) = await Task.Run(() =>
            {
                using TransferJournal journal = TransferJournal.Open(root.RootPath);
                var result = journal.RepairDatabaseConsistency(root.RootPath);
                journal.VacuumDatabase();
                return result;
            }, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                libraryId = root.Id,
                scannedCount,
                removedGhostCount
            });
        });

        endpoints.MapPost("/api/tools/exif-sync", async (
            ExifSyncToolRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_UNAVAILABLE", "Library root directory is unavailable.");
            }

            bool syncMtime = body?.SyncLastWriteTime ?? true;
            bool syncCtime = body?.SyncCreationTime ?? false;
            if (!syncMtime && !syncCtime)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Select at least one timestamp option.");
            }

            (int scanned, int updated, int skipped) = await Task.Run(() =>
            {
                var extractor = new ExifMetadataExtractor();
                int s = 0, u = 0, sk = 0;
                foreach (string file in Directory.EnumerateFiles(root.RootPath, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    string rel = Path.GetRelativePath(root.RootPath, file);
                    if (rel.StartsWith(TransferJournal.MetadataFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                    s++;
                    MediaMetadata meta = extractor.Extract(file);
                    if (!meta.DateTimeOriginal.HasValue)
                    {
                        sk++;
                        continue;
                    }

                    DateTime target = meta.DateTimeOriginal.Value;
                    try
                    {
                        bool changed = false;
                        if (syncMtime && Math.Abs((File.GetLastWriteTime(file) - target).TotalSeconds) > 2)
                        {
                            File.SetLastWriteTime(file, target);
                            changed = true;
                        }
                        if (syncCtime && Math.Abs((File.GetCreationTime(file) - target).TotalSeconds) > 2)
                        {
                            File.SetCreationTime(file, target);
                            changed = true;
                        }
                        if (changed) u++;
                        else sk++;
                    }
                    catch
                    {
                        sk++;
                    }
                }
                return (s, u, sk);
            }, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                libraryId = root.Id,
                scannedCount = scanned,
                updatedCount = updated,
                skippedCount = skipped
            });
        });

        endpoints.MapPost("/api/tools/reclaim-writer", (
            LibraryMaintenanceRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            string lockPath = Path.Combine(root!.RootPath, TransferJournal.MetadataFolderName, "writer.lock");
            bool reclaimed = false;
            if (File.Exists(lockPath))
            {
                File.Delete(lockPath);
                reclaimed = true;
            }
            return Results.Ok(new { libraryId = root.Id, reclaimed });
        });

        endpoints.MapGet("/api/tools/organize-scheme", (
            string? libraryId,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, libraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            string currentScheme = "month";
            string dbPath = TransferJournal.ResolveDatabasePath(root!.RootPath);
            if (File.Exists(dbPath))
            {
                try
                {
                    using TransferJournal journal = TransferJournal.OpenReadOnly(root.RootPath);
                    OrganizeScheme? recorded = journal.GetOrganizeScheme();
                    if (recorded.HasValue) currentScheme = OrganizeSchemes.ToToken(recorded.Value);
                }
                catch { }
            }

            return Results.Ok(new { libraryId = root.Id, currentScheme });
        });

        endpoints.MapPost("/api/tools/include-library", async (
            IncludeLibraryRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (body is null || string.IsNullOrWhiteSpace(body.TargetPath) || !Path.IsPathFullyQualified(body.TargetPath.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Absolute target library path is required.");
            }

            string target = Path.GetFullPath(body.TargetPath.Trim());
            if (!Directory.Exists(target))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "PATH_NOT_FOUND", "Target library folder does not exist.");
            }

            try
            {
                await Task.Run(() => new LibraryCatalog(root!.RootPath).Include(target), ct).ConfigureAwait(false);
                registry.Refresh();
                return Results.Ok(new { included = true, libraryId = root!.Id, targetPath = target });
            }
            catch (Exception ex)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INCLUDE_LIBRARY_FAILED", ex.Message);
            }
        });

        endpoints.MapGet("/api/tools/iphone-sync-folders/scan", async (
            string? libraryId,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, libraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            var items = await Task.Run(
                () => IPhoneSyncFolderMaintenanceService.ScanSyncFolders(root!.RootPath),
                ct).ConfigureAwait(false);

            return Results.Ok(new { libraryId = root!.Id, items });
        });

        endpoints.MapPost("/api/tools/iphone-sync-folders/merge", async (
            SyncFolderMergeRequest? body,
            CancellationToken ct) =>
        {
            if (body is null
                || string.IsNullOrWhiteSpace(body.OldFolder)
                || string.IsNullOrWhiteSpace(body.NewFolder)
                || !Path.IsPathFullyQualified(body.OldFolder.Trim())
                || !Path.IsPathFullyQualified(body.NewFolder.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Valid absolute OldFolder and NewFolder are required.");
            }

            IPhoneSyncFolderMergeResult result = await IPhoneSyncFolderMaintenanceService
                .MergeSyncFolderAsync(body.OldFolder.Trim(), body.NewFolder.Trim(), cancellationToken: ct)
                .ConfigureAwait(false);

            return Results.Ok(result);
        });

        endpoints.MapPost("/api/tools/iphone-sync-folders/cleanup", (SyncFolderCleanupRequest? body) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Folder) || !Path.IsPathFullyQualified(body.Folder.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Valid absolute Folder is required.");
            }

            try
            {
                IPhoneSyncFolderMaintenanceService.CleanupToRecycleBin(body.Folder.Trim());
                return Results.Ok(new { cleaned = true, folder = body.Folder.Trim() });
            }
            catch (Exception ex)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "CLEANUP_FAILED", ex.Message);
            }
        });

        endpoints.MapPost("/api/tools/iphone-sync-folders/ignore", (
            SyncFolderIgnoreRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (body is null || string.IsNullOrWhiteSpace(body.Folder))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Folder path is required.");
            }

            using TransferJournal journal = TransferJournal.Open(root!.RootPath);
            journal.AddIgnoredSyncFolder(body.Folder.Trim());
            return Results.Ok(new { ignored = true, folder = body.Folder.Trim() });
        });

        endpoints.MapGet("/api/tools/near-duplicates/summary", (
            string? libraryId,
            LibraryRootRegistry registry) =>
        {
            if (!TryResolveLibrary(registry, libraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return Results.Ok(new { libraryId = root.Id, hasSummary = false, summary = (object?)null });
            }

            NearDuplicateScanSummary? summary = NearDuplicateScanner.GetLastSummary(root.RootPath);
            return Results.Ok(new
            {
                libraryId = root.Id,
                hasSummary = summary is not null,
                summary = summary is null ? null : new
                {
                    scannedAtUtc = summary.ScannedAtUtc,
                    groupCount = summary.GroupCount,
                    duplicateItemCount = summary.DuplicateItemCount,
                    reclaimableBytes = summary.ReclaimableBytes,
                    reclaimableText = ByteSize.Humanize(summary.ReclaimableBytes)
                }
            });
        });

        endpoints.MapPost("/api/tools/near-duplicates/scan", async (
            NearDuplicateScanRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (!TryResolveLibrary(registry, body?.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            if (!Directory.Exists(root!.RootPath) || !File.Exists(TransferJournal.ResolveDatabasePath(root.RootPath)))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Archive database not found.");
            }

            var scanner = new NearDuplicateScanner(new StbNearDuplicateDecoder());
            NearDuplicateScanResult result = await scanner.ScanAsync(root.RootPath, onProgress: null, ct).ConfigureAwait(false);

            return Results.Ok(new
            {
                libraryId = root.Id,
                summary = new
                {
                    scannedAtUtc = result.Summary.ScannedAtUtc,
                    groupCount = result.Summary.GroupCount,
                    duplicateItemCount = result.Summary.DuplicateItemCount,
                    reclaimableBytes = result.Summary.ReclaimableBytes,
                    reclaimableText = ByteSize.Humanize(result.Summary.ReclaimableBytes)
                },
                groups = result.Groups.Select(g => new
                {
                    groupId = g.GroupId,
                    isVideoGroup = g.IsVideoGroup,
                    maxHammingDistance = g.MaxHammingDistance,
                    items = g.Items.Select(it => new
                    {
                        root = it.Root,
                        relativePath = it.RelativePath,
                        fileName = Path.GetFileName(it.RelativePath),
                        format = it.Format,
                        sizeBytes = it.SizeBytes,
                        totalSizeBytes = it.TotalSizeBytes,
                        sizeText = ByteSize.Humanize(it.TotalSizeBytes),
                        width = it.Width,
                        height = it.Height,
                        deviceName = it.DeviceName,
                        takenAt = it.TakenAt,
                        archivedAt = it.ArchivedAt,
                        isVideo = it.IsVideo,
                        hasLiveMotionClip = it.HasLiveMotionClip,
                        pairedMotionRelativePath = it.PairedMotionRelativePath,
                        pairedMotionSizeBytes = it.PairedMotionSizeBytes,
                        isRecommendedKeep = it.IsRecommendedKeep,
                        thumbUrl = $"/api/libraries/{Uri.EscapeDataString(root.Id)}/thumb/{string.Join('/', it.RelativePath.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString))}?size=sm"
                    }).ToList()
                }).ToList()
            });
        });

        endpoints.MapPost("/api/tools/near-duplicates/recycle", (
            NearDuplicateRecycleRequest? body,
            LibraryRootRegistry registry,
            CancellationToken ct) =>
        {
            if (body is null || body.Items is null || body.Items.Count == 0)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "At least one item is required.");
            }

            if (!TryResolveLibrary(registry, body.LibraryId, out LibraryRoot? root, out IResult? err))
            {
                return err!;
            }

            var allowedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                LongPath.NormalizeIdentityPath(root!.RootPath)
            };
            if (File.Exists(Path.Combine(root.RootPath, TransferJournal.MetadataFolderName, "library.json")))
            {
                var catalog = new LibraryCatalog(root.RootPath);
                foreach (var m in catalog.Members)
                {
                    allowedRoots.Add(LongPath.NormalizeIdentityPath(m.Root));
                }
            }

            var maintenance = new LibraryMaintenanceService();
            int recycledCount = 0;
            var errors = new List<string>();

            foreach (NearDuplicateRecycleItemRequest item in body.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(item.Root) ||
                    string.IsNullOrWhiteSpace(item.RelativePath) ||
                    string.IsNullOrWhiteSpace(item.KeeperRoot) ||
                    string.IsNullOrWhiteSpace(item.KeeperRelativePath))
                {
                    errors.Add("Missing required path fields.");
                    continue;
                }

                if (!allowedRoots.Contains(LongPath.NormalizeIdentityPath(item.Root)) ||
                    !allowedRoots.Contains(LongPath.NormalizeIdentityPath(item.KeeperRoot)))
                {
                    errors.Add($"Path outside registered library: {item.RelativePath}");
                    continue;
                }

                try
                {
                    maintenance.RecycleNearDuplicate(
                        item.Root,
                        item.RelativePath,
                        item.KeeperRoot,
                        item.KeeperRelativePath,
                        item.PairedMotionRelativePath,
                        ct);
                    recycledCount++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    errors.Add($"{item.RelativePath}: {ex.Message}");
                }
            }

            return Results.Ok(new
            {
                libraryId = root.Id,
                recycledCount,
                errors
            });
        });

        return endpoints;
    }

    private static bool TryResolveLibrary(
        LibraryRootRegistry registry,
        string? libraryId,
        out LibraryRoot? root,
        out IResult? error)
    {
        registry.Refresh();
        root = string.IsNullOrWhiteSpace(libraryId)
            ? registry.GetPrimaryRoot()
            : (registry.TryGet(libraryId, out LibraryRoot? found) ? found : null);

        if (root is null)
        {
            error = ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Archive library not found.");
            return false;
        }

        if (root.IsInaccessible)
        {
            error = ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            return false;
        }

        error = null;
        return true;
    }
}
