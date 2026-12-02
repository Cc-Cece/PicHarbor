using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Reorganize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record ReorganizeToolRequest(string? LibraryId = null, string? Scheme = null);

public sealed record LibraryMaintenanceRequest(string? LibraryId = null);

public sealed record RestoreRecycledRequest(string? LibraryId = null, string? OperationId = null);

public sealed record DbPruneToolRequest(string? LibraryId = null, int RetainDays = 90);

public sealed record ExifSyncToolRequest(string? LibraryId = null, bool SyncLastWriteTime = true, bool SyncCreationTime = false);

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
            LibraryCheckResult result = await maintenance.CheckAsync(catalog, ct).ConfigureAwait(false);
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

            int retainDays = Math.Clamp(body?.RetainDays ?? 90, 0, 3650);
            DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-retainDays);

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
