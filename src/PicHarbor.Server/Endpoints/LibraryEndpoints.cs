using System.Security.Cryptography;
using System.Text;
using Microsoft.Net.Http.Headers;
using PicHarbor.AppServices.Search;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public static class LibraryEndpoints
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 500;

    public static IEndpointRouteBuilder MapLibraryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/libraries", (LibraryRootRegistry registry, ISearchCatalogReader catalogReader) =>
        {
            registry.Refresh();
            var items = registry.All.Select(root => new
            {
                id = root.Id,
                libraryGroupId = ResolveLibraryGroupId(root.RootPath, root.Id),
                name = root.Name,
                rootPath = root.RootPath,
                driveLetter = root.DriveLetter,
                totalBytes = root.TotalBytes,
                availableFreeBytes = root.AvailableFreeBytes,
                hasArchive = root.HasArchive,
                isInaccessible = root.IsInaccessible,
                accessState = root.AccessState,
                hasCachedCatalog = LibraryCatalog.HasCachedCatalog(root.RootPath),
                isPrimary = root.IsPrimary,
                isSystemDrive = root.IsSystemDrive,
                available = !root.IsInaccessible && catalogReader.HasArchiveOrCatalog(root.RootPath)
            });

            return Results.Ok(new { primaryRootId = registry.PrimaryRootId, libraries = items });
        });

        endpoints.MapGet("/api/libraries/{libraryId}/version", (
            string libraryId,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (root!.IsInaccessible && !LibraryCatalog.HasCachedCatalog(root.RootPath))
            {
                return ApiError.Result(
                    StatusCodes.Status403Forbidden,
                    "ARCHIVE_INACCESSIBLE",
                    "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            if (!catalogReader.HasArchiveOrCatalog(root.RootPath))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_UNAVAILABLE", "Library root directory is unavailable.");
            }

            IReadOnlyList<ManifestSearchRow> rows;
            try
            {
                rows = catalogReader.ReadLibrarySearchRows(root.RootPath);
            }
            catch (UnauthorizedAccessException)
            {
                return ApiError.Result(
                    StatusCodes.Status403Forbidden,
                    "ARCHIVE_INACCESSIBLE",
                    "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }
            catch (FileNotFoundException)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Library catalog database not found.");
            }

            string[] offlineRoots = rows
                .Where(r => r.Availability != ReplicaState.Available && !string.IsNullOrWhiteSpace(r.ArchiveRoot))
                .Select(r => r.ArchiveRoot!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            string catalogVersion = ComputeCatalogVersion(root, rows);
            bool fromCachedCatalog = root.IsInaccessible && LibraryCatalog.HasCachedCatalog(root.RootPath);

            return Results.Ok(new
            {
                libraryId = root.Id,
                libraryGroupId = ResolveLibraryGroupId(root.RootPath, root.Id),
                totalCount = rows.Count,
                catalogVersion,
                archiveInaccessible = root.IsInaccessible,
                fromCachedCatalog,
                offlineRoots
            });
        });

        endpoints.MapGet("/api/libraries/{libraryId}/gallery", (
            string libraryId,
            int? page,
            int? pageSize,
            string? sort,
            bool? desc,
            string? category,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader) =>
        {
            return ExecutePagedQuery(
                libraryId,
                registry,
                catalogReader,
                q: null,
                from: null,
                to: null,
                type: "All (全部)",
                camera: null,
                hasGps: false,
                includeHeic: true,
                category: category,
                sort: sort,
                desc: desc ?? true,
                page: page ?? 1,
                pageSize: pageSize ?? DefaultPageSize);
        });

        endpoints.MapGet("/api/libraries/{libraryId}/search", (
            string libraryId,
            string? q,
            string? from,
            string? to,
            string? type,
            string? camera,
            bool? hasGps,
            bool? includeHeic,
            string? category,
            string? sort,
            bool? desc,
            int? page,
            int? pageSize,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader) =>
        {
            return ExecutePagedQuery(
                libraryId,
                registry,
                catalogReader,
                q: q,
                from: from,
                to: to,
                type: string.IsNullOrWhiteSpace(type) ? "All (全部)" : type,
                camera: camera,
                hasGps: hasGps ?? false,
                includeHeic: includeHeic ?? true,
                category: category,
                sort: sort,
                desc: desc ?? true,
                page: page ?? 1,
                pageSize: pageSize ?? DefaultPageSize);
        });

        endpoints.MapGet("/api/libraries/{libraryId}/items/{*relativePath}", (
            string libraryId,
            string? relativePath,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader,
            ILoggerFactory loggerFactory) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            ILogger logger = loggerFactory.CreateLogger("PicHarbor.Server.LibraryEndpoints");
            if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, relativePath, out string resolvedPath, out SafePathFailureReason failureReason, logger))
            {
                if (failureReason == SafePathFailureReason.AccessDenied)
                {
                    return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested item path was denied.");
                }

                return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Invalid or out-of-root item path.");
            }

            IReadOnlyList<ManifestSearchRow> rows;
            try
            {
                rows = catalogReader.ReadLibrarySearchRows(root.RootPath);
            }
            catch (UnauthorizedAccessException)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }
            catch (FileNotFoundException)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Library catalog database not found.");
            }

            string normalizedTarget = NormalizeRelative(relativePath!);
            ManifestSearchRow? match = rows.FirstOrDefault(r =>
                string.Equals(NormalizeRelative(r.RelativePath), normalizedTarget, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ITEM_NOT_FOUND", "Media item not found in library catalog.");
            }

            Dictionary<string, string> liveVideoRelByImageKey = BuildLiveVideoRelativeMap(rows);
            string matchKey = SelectionKeyOf(match);
            object? liveVideo = BuildLiveVideoDto(root.Id, matchKey, liveVideoRelByImageKey);

            MediaType mediaType = MediaTypeClassifier.Classify(match.RelativePath);
            return Results.Ok(new
            {
                libraryId = root.Id,
                relativePath = NormalizeRelative(match.RelativePath),
                fileName = Path.GetFileName(match.RelativePath),
                mediaId = match.MediaId,
                mediaType = mediaType.ToString().ToLowerInvariant(),
                capturedAt = match.CapturedAt,
                sizeBytes = match.SizeBytes,
                sizeText = ByteSize.Humanize(match.SizeBytes),
                cameraMake = match.CameraMake,
                cameraModel = match.CameraModel,
                gpsLatitude = match.GpsLatitude,
                gpsLongitude = match.GpsLongitude,
                isLivePhoto = liveVideo is not null,
                liveVideo,
                isOffline = match.Availability != ReplicaState.Available,
                fileExists = File.Exists(resolvedPath)
            });
        });

        endpoints.MapGet("/api/libraries/{libraryId}/files/{*relativePath}", (
            string libraryId,
            string? relativePath,
            LibraryRootRegistry registry,
            ILoggerFactory loggerFactory,
            HttpContext context) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            ILogger logger = loggerFactory.CreateLogger("PicHarbor.Server.LibraryEndpoints");
            if (!SafePathGuard.TryResolveInsideRoot(root.RootPath, relativePath, out string resolvedPath, out SafePathFailureReason failureReason, logger))
            {
                if (failureReason == SafePathFailureReason.AccessDenied)
                {
                    return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested file path was denied.");
                }

                return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Invalid or out-of-root file path.");
            }

            var info = new FileInfo(resolvedPath);
            if (!info.Exists)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ITEM_NOT_FOUND", "File not found.");
            }

            string contentType = MediaEndpoints.ResolveContentType(resolvedPath);
            (DateTimeOffset lastModifiedUtc, EntityTagHeaderValue entityTag) = MediaEndpoints.ComputeFileValidators(info);

            context.Response.Headers[HeaderNames.CacheControl] = "private, max-age=3600";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(
                resolvedPath,
                contentType: contentType,
                fileDownloadName: Path.GetFileName(resolvedPath),
                lastModified: lastModifiedUtc,
                entityTag: entityTag,
                enableRangeProcessing: false);
        });

        endpoints.MapGet("/api/libraries/{libraryId}/stats", async (
            string libraryId,
            LibraryRootRegistry registry,
            CancellationToken cancellationToken) =>
        {
            registry.Refresh();
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (root!.IsInaccessible)
            {
                return ApiError.Result(
                    StatusCodes.Status403Forbidden,
                    "ARCHIVE_INACCESSIBLE",
                    "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            string dbPath = TransferJournal.ResolveDatabasePath(root.RootPath);
            bool hasDatabase = File.Exists(dbPath)
                || File.Exists(Path.Combine(root.RootPath, TransferJournal.MetadataFolderName, "library.json"))
                || LibraryCatalog.HasCachedCatalog(root.RootPath);

            if (!Directory.Exists(root.RootPath) || !hasDatabase)
            {
                return Results.Ok(new
                {
                    libraryId = root.Id,
                    rootPath = root.RootPath,
                    databasePath = dbPath,
                    hasDatabase = false,
                    totalFiles = 0,
                    itemCount = 0,
                    totalBytes = 0L,
                    totalSizeText = ByteSize.Humanize(0),
                    photosCount = 0,
                    standalonePhotosCount = 0,
                    livePhotosCount = 0,
                    videosCount = 0,
                    standaloneVideosCount = 0,
                    liveMotionVideosCount = 0,
                    screenshotsCount = 0,
                    otherCount = 0,
                    auxiliaryFilesCount = 0,
                    lastBackupTime = (DateTimeOffset?)null,
                    totalSpaceBytes = root.TotalBytes,
                    availableFreeBytes = root.AvailableFreeBytes,
                    availableFreeText = ByteSize.Humanize(root.AvailableFreeBytes),
                    devices = Array.Empty<object>()
                });
            }

            DeviceIdentityService.TryInheritLegacyIPhonesInDatabase(root.RootPath);
            ArchiveSummaryStats stats;
            try
            {
                stats = await ArchiveRepository.GetStatsAsync(root.RootPath, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return ApiError.Result(
                    StatusCodes.Status403Forbidden,
                    "ARCHIVE_INACCESSIBLE",
                    "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }
            catch (FileNotFoundException)
            {
                return Results.Ok(new
                {
                    libraryId = root.Id,
                    rootPath = root.RootPath,
                    databasePath = dbPath,
                    hasDatabase = false,
                    totalFiles = 0,
                    itemCount = 0,
                    totalBytes = 0L,
                    totalSizeText = ByteSize.Humanize(0),
                    photosCount = 0,
                    standalonePhotosCount = 0,
                    livePhotosCount = 0,
                    videosCount = 0,
                    standaloneVideosCount = 0,
                    liveMotionVideosCount = 0,
                    screenshotsCount = 0,
                    otherCount = 0,
                    auxiliaryFilesCount = 0,
                    lastBackupTime = (DateTimeOffset?)null,
                    totalSpaceBytes = root.TotalBytes,
                    availableFreeBytes = root.AvailableFreeBytes,
                    availableFreeText = ByteSize.Humanize(root.AvailableFreeBytes),
                    devices = Array.Empty<object>()
                });
            }

            var deviceList = new List<object>(stats.Devices.Count);
            foreach (DeviceRecord dev in stats.Devices)
            {
                int devSessions = 0;
                int devFiles = 0;
                long devBytes = 0;
                var recentSessions = new List<object>();

                DateTimeOffset? firstSeen = dev.LastSeen;
                try
                {
                    (devSessions, devFiles, devBytes) = await ArchiveRepository
                        .GetDeviceBackupSummaryAsync(root.RootPath, dev.Udid)
                        .ConfigureAwait(false);
                    IReadOnlyList<BackupSessionRecord> sessions = await ArchiveRepository
                        .GetBackupSessionsAsync(root.RootPath, dev.Udid)
                        .ConfigureAwait(false);
                    if (sessions.Count > 0)
                    {
                        firstSeen = sessions.Min(x => x.StartedAt);
                    }
                    foreach (BackupSessionRecord s in sessions)
                    {
                        recentSessions.Add(new
                        {
                            sessionId = s.Id,
                            storageId = s.StorageId,
                            archiveRoot = s.ArchiveRoot,
                            startedAt = s.StartedAt,
                            finishedAt = s.FinishedAt,
                            filesCount = s.FilesCount,
                            totalBytes = s.TotalSizeBytes,
                            totalSizeText = ByteSize.Humanize(s.TotalSizeBytes),
                            status = s.Status
                        });
                    }
                }
                catch
                {
                    // Legacy or partial database without session tables
                }

                bool isIPhone = DeviceIdentityService.IsIPhonePlatform(dev.DeviceType, dev.Udid);
                string? validDeviceCode = DeviceCodeIdentity.IsValidDeviceCode(dev.DeviceCode) ? dev.DeviceCode : null;
                bool needsIdentityUpdate = DeviceIdentityService.NeedsIdentityUpdate(validDeviceCode, dev.IsTemporary, dev.DeviceType, dev.Udid);
                bool pendingAutoInherit = DeviceIdentityService.IsPendingIPhoneAutoInherit(validDeviceCode, dev.IsTemporary, dev.DeviceType, dev.Udid);

                deviceList.Add(new
                {
                    udid = dev.Udid,
                    deviceCode = validDeviceCode,
                    isTemporary = dev.IsTemporary,
                    isIPhone,
                    needsIdentityUpdate,
                    pendingAutoInherit,
                    legacyPhCode = dev.LegacyPhCode,
                    name = dev.Name ?? dev.Model ?? dev.Udid,
                    model = dev.Model ?? "",
                    firstSeen,
                    lastSeen = dev.LastSeen,
                    hardwareSerial = dev.HardwareSerial,
                    deviceType = dev.DeviceType ?? (dev.Udid.StartsWith("android:", StringComparison.OrdinalIgnoreCase) ? "Android" : "iPhone"),
                    totalSessions = devSessions,
                    totalFiles = devFiles,
                    totalBytes = devBytes,
                    totalSizeText = ByteSize.Humanize(devBytes),
                    recentSessions
                });
            }

            return Results.Ok(new
            {
                libraryId = root.Id,
                rootPath = root.RootPath,
                databasePath = dbPath,
                hasDatabase = true,
                totalFiles = stats.TotalFiles,
                itemCount = stats.ItemCount,
                totalBytes = stats.TotalBytes,
                totalSizeText = ByteSize.Humanize(stats.TotalBytes),
                photosCount = stats.PhotosCount,
                standalonePhotosCount = stats.StandalonePhotosCount,
                livePhotosCount = stats.LivePhotosCount,
                videosCount = stats.VideosCount,
                standaloneVideosCount = stats.StandaloneVideosCount,
                liveMotionVideosCount = stats.LiveMotionVideosCount,
                screenshotsCount = stats.ScreenshotsCount,
                otherCount = stats.OtherCount,
                auxiliaryFilesCount = stats.AuxiliaryFilesCount,
                lastBackupTime = stats.LastBackupTime,
                totalSpaceBytes = root.TotalBytes,
                availableFreeBytes = root.AvailableFreeBytes,
                availableFreeText = ByteSize.Humanize(root.AvailableFreeBytes),
                devices = deviceList
            });
        });

        endpoints.MapGet("/api/libraries/{libraryId}/pending", (
            string libraryId,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            return Results.Ok(BuildPendingListResponse(registry, root!, catalogReader));
        });

        endpoints.MapPut("/api/libraries/{libraryId}/pending", (
            string libraryId,
            UpdatePendingListRequest? request,
            LibraryRootRegistry registry,
            ISearchCatalogReader catalogReader,
            ServerSettingsStore settingsStore) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (request is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            if (!Directory.Exists(root.RootPath))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_UNAVAILABLE", "Library root directory is unavailable.");
            }

            using TransferJournal journal = TransferJournal.Open(root.RootPath);

            if (request.Clear)
            {
                journal.ClearGooglePhotosManualSelections();
            }

            if (request.Remove is { Length: > 0 })
            {
                string[] toRemove = request.Remove
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(NormalizePendingKey)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (toRemove.Length > 0)
                {
                    journal.BatchRemoveGooglePhotosManualSelections(toRemove);
                    journal.CascadeRemoveOrphanedGooglePhotosAutofills();
                }
            }

            int autoCompletedCount = 0;
            if (request.Add is { Length: > 0 })
            {
                string[] toAdd = request.Add
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(NormalizePendingKey)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (toAdd.Length > 0)
                {
                    journal.BatchAddGooglePhotosManualSelections(toAdd, isAutofilled: false);

                    ServerPreferences prefs = settingsStore.Snapshot().Preferences ?? new ServerPreferences();
                    string[] autofills = ResolveSmartBindingSiblings(root.RootPath, toAdd, prefs);
                    if (autofills.Length > 0)
                    {
                        journal.BatchAddGooglePhotosManualSelections(autofills, isAutofilled: true);
                        autoCompletedCount = autofills.Length;
                    }
                }
            }

            return Results.Ok(BuildPendingListResponse(registry, root, catalogReader, autoCompletedCount));
        });

        return endpoints;
    }

    private static IResult ExecutePagedQuery(
        string libraryId,
        LibraryRootRegistry registry,
        ISearchCatalogReader catalogReader,
        string? q,
        string? from,
        string? to,
        string type,
        string? camera,
        bool hasGps,
        bool includeHeic,
        string? category,
        string? sort,
        bool desc,
        int page,
        int pageSize)
    {
        if (!registry.TryGet(libraryId, out LibraryRoot? root))
        {
            return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
        }

        if (page < 1 || pageSize < 1 || pageSize > MaxPageSize)
        {
            return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_QUERY", $"page must be >= 1 and pageSize must be between 1 and {MaxPageSize}.");
        }

        if (root!.IsInaccessible && !LibraryCatalog.HasCachedCatalog(root.RootPath))
        {
            return ApiError.Result(
                StatusCodes.Status403Forbidden,
                "ARCHIVE_INACCESSIBLE",
                "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
        }

        if (!catalogReader.HasArchiveOrCatalog(root.RootPath))
        {
            return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_UNAVAILABLE", "Library root directory is unavailable.");
        }

        IReadOnlyList<ManifestSearchRow> rows;
        try
        {
            rows = catalogReader.ReadLibrarySearchRows(root.RootPath);
        }
        catch (UnauthorizedAccessException)
        {
            return ApiError.Result(
                StatusCodes.Status403Forbidden,
                "ARCHIVE_INACCESSIBLE",
                "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
        }
        catch (FileNotFoundException)
        {
            return ApiError.Result(StatusCodes.Status404NotFound, "DATABASE_NOT_FOUND", "Library catalog database not found.");
        }

        // Merged library view (matching WPF): keep all storage roots of the library
        // and tag each item with its owning rootId and availability.
        string[] offlineRoots = rows
            .Where(r => r.Availability != ReplicaState.Available && !string.IsNullOrWhiteSpace(r.ArchiveRoot))
            .Select(r => r.ArchiveRoot!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        SearchViewCategory viewCategory = ParseCategory(category);
        SearchSortMode sortMode = ParseSortMode(sort);
        IReadOnlySet<string>? pendingKeys = viewCategory == SearchViewCategory.PendingTransfer
            ? ReadPendingSelectionKeys(root.RootPath)
            : null;

        var request = new SearchQueryRequest(
            ArchivePath: root.RootPath,
            FromDate: from,
            ToDate: to,
            SelectedType: type,
            CameraFilter: camera,
            HasGpsOnly: hasGps,
            IncludeHeic: includeHeic,
            FileNameKeyword: q,
            Category: viewCategory,
            PendingSelectionKeys: pendingKeys);

        SearchQuerySnapshot snapshot = SearchQueryService.ExecuteQuery(rows, request);
        SearchQueryService.SortHits(snapshot.Hits, snapshot.DisplayByPath, sortMode, desc);
        Dictionary<string, string> liveVideoRelByImageKey = BuildLiveVideoRelativeMap(rows);

        int total = snapshot.Hits.Count;
        int offset = (page - 1) * pageSize;
        int take = offset >= total ? 0 : Math.Min(pageSize, total - offset);

        var pageHits = new List<object>(take);
        for (int i = 0; i < take; i++)
        {
            MediaSearchHit hit = snapshot.Hits[offset + i];
            string rel = NormalizeRelative(hit.RelativePath);
            snapshot.DisplayByPath.TryGetValue(hit.RelativePath, out SearchDisplayMeta? meta);
            string itemRootId = ResolveItemRootId(registry, hit.ArchiveRoot, root.Id);
            string itemRootPath = !string.IsNullOrWhiteSpace(hit.ArchiveRoot) ? hit.ArchiveRoot : root.RootPath;
            object? liveVideo = hit.Availability == ReplicaState.Available
                ? BuildLiveVideoDto(itemRootId, hit.SelectionKey, liveVideoRelByImageKey)
                : null;

            string deviceName = InferDeviceFolderFromRelativePath(rel);
            int pixelWidth = 0;
            int pixelHeight = 0;
            if (!root.IsInaccessible && hit.Availability == ReplicaState.Available)
            {
                string fullMediaPath = Path.Combine(itemRootPath, hit.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                MediaDimensionCache.TryGetDimensions(fullMediaPath, out pixelWidth, out pixelHeight);
            }

            pageHits.Add(new
            {
                rootId = itemRootId,
                archiveRoot = itemRootPath,
                relativePath = rel,
                fileName = Path.GetFileName(hit.RelativePath),
                mediaId = hit.MediaId,
                selectionKey = hit.SelectionKey,
                capturedAt = hit.CapturedAt,
                sizeBytes = hit.SizeBytes,
                sizeText = ByteSize.Humanize(hit.SizeBytes),
                mediaType = hit.Type.ToString().ToLowerInvariant(),
                pixelWidth,
                pixelHeight,
                cameraModel = meta?.Camera ?? "",
                deviceName,
                gpsCoordinates = meta?.Gps ?? "",
                isLivePhoto = liveVideo is not null || snapshot.LivePairKeys.Contains(hit.SelectionKey),
                liveVideo,
                availability = hit.Availability.ToString().ToLowerInvariant(),
                isOffline = hit.Availability != ReplicaState.Available
            });
        }

        bool fromCachedCatalog = root.IsInaccessible && LibraryCatalog.HasCachedCatalog(root.RootPath);
        string catalogVersion = ComputeCatalogVersion(root, rows);

        return Results.Ok(new
        {
            libraryId = root.Id,
            libraryGroupId = ResolveLibraryGroupId(root.RootPath, root.Id),
            page,
            pageSize,
            totalCount = total,
            hasMore = offset + take < total,
            catalogVersion,
            archiveInaccessible = root.IsInaccessible,
            fromCachedCatalog,
            offlineRoots,
            accessErrorCode = root.IsInaccessible ? "ARCHIVE_INACCESSIBLE" : null,
            cameraModels = snapshot.CameraModels,
            items = pageHits
        });
    }

    private static string ComputeCatalogVersion(LibraryRoot root, IReadOnlyList<ManifestSearchRow> rows)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string header = $"{rows.Count}|{(root.IsInaccessible ? 1 : 0)}\n";
        hasher.AppendData(Encoding.UTF8.GetBytes(header));
        for (int i = 0; i < rows.Count; i++)
        {
            ManifestSearchRow r = rows[i];
            string line = $"{r.RelativePath}|{r.MediaId ?? ""}|{r.SizeBytes}|{(int)r.Availability}|{r.CapturedAt?.UtcTicks ?? 0}\n";
            hasher.AppendData(Encoding.UTF8.GetBytes(line));
        }
        return Convert.ToHexString(hasher.GetHashAndReset())[..16].ToLowerInvariant();
    }

    private static SearchViewCategory ParseCategory(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "video" or "videos" or "videoonly" => SearchViewCategory.VideoOnly,
            "photo" or "photos" or "photoonly" => SearchViewCategory.PhotoOnly,
            "photoandlive" => SearchViewCategory.PhotoAndLive,
            "live" or "livephoto" or "livephotos" => SearchViewCategory.LivePhoto,
            "screenshot" or "screenshots" => SearchViewCategory.Screenshot,
            "inbox" or "watchfolder" or "watch" => SearchViewCategory.WatchFolder,
            "pending" or "pendingtransfer" => SearchViewCategory.PendingTransfer,
            _ => SearchViewCategory.All
        };

    private static SearchSortMode ParseSortMode(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "name" or "filename" => SearchSortMode.FileName,
            "size" => SearchSortMode.Size,
            "type" or "mediatype" => SearchSortMode.MediaType,
            "camera" => SearchSortMode.Camera,
            _ => SearchSortMode.Captured
        };

    private static bool SameRootPath(string a, string b) =>
        string.Equals(
            a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelative(string path) =>
        path.Replace('\\', '/').TrimStart('/');

    private static string InferDeviceFolderFromRelativePath(string normalizedRelative)
    {
        int slash = normalizedRelative.IndexOf('/');
        if (slash <= 0)
        {
            return "";
        }

        string first = normalizedRelative[..slash];
        if (string.IsNullOrWhiteSpace(first) || first.StartsWith('.'))
        {
            return "";
        }

        // Skip date-only top-level folders (YYYY, YYYY-MM, YYYY-MM-DD).
        if ((first.Length == 4 && first.All(char.IsDigit))
            || (first.Length == 7 && first[4] == '-' && first[..4].All(char.IsDigit) && first[5..].All(char.IsDigit))
            || (first.Length == 10 && first[4] == '-' && first[7] == '-'
                && first[..4].All(char.IsDigit) && first[5..7].All(char.IsDigit) && first[8..].All(char.IsDigit)))
        {
            return "";
        }

        return first;
    }

    private static string SelectionKeyOf(ManifestSearchRow row) =>
        row.MediaId is null ? row.RelativePath.Replace('\\', '/') : "#media/" + row.MediaId;

    private static Dictionary<string, string> BuildLiveVideoRelativeMap(IReadOnlyList<ManifestSearchRow> rows)
    {
        var rowByKey = new Dictionary<string, ManifestSearchRow>(rows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ManifestSearchRow row in rows)
        {
            rowByKey.TryAdd(SelectionKeyOf(row), row);
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string imageKey, string videoKey) in LivePhotoDetector.FindLibraryPairs(rows))
        {
            if (rowByKey.TryGetValue(videoKey, out ManifestSearchRow? videoRow)
                && videoRow.Availability == ReplicaState.Available)
            {
                map.TryAdd(imageKey, NormalizeRelative(videoRow.RelativePath));
            }
        }

        return map;
    }

    private static object? BuildLiveVideoDto(
        string libraryId,
        string imageSelectionKey,
        IReadOnlyDictionary<string, string> liveVideoRelByImageKey)
    {
        if (!liveVideoRelByImageKey.TryGetValue(imageSelectionKey, out string? videoRel))
        {
            return null;
        }

        string encodedPath = string.Join('/', videoRel.Split('/').Select(Uri.EscapeDataString));
        return new
        {
            relativePath = videoRel,
            streamUrl = $"/api/libraries/{Uri.EscapeDataString(libraryId)}/stream/{encodedPath}"
        };
    }

    private static string NormalizePendingKey(string key)
    {
        string trimmed = key.Trim();
        return trimmed.StartsWith("#media/", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : NormalizeRelative(trimmed);
    }

    private static HashSet<string> ReadPendingSelectionKeys(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            using TransferJournal journal = TransferJournal.OpenReadOnly(rootPath);
            return journal.GetGooglePhotosManualSelections();
        }
        catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static object BuildPendingListResponse(LibraryRootRegistry registry, LibraryRoot root, ISearchCatalogReader catalogReader, int autoCompletedCount = 0)
    {
        Dictionary<string, bool> autofilledMap;
        if (!Directory.Exists(root.RootPath))
        {
            autofilledMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            try
            {
                using TransferJournal journal = TransferJournal.OpenReadOnly(root.RootPath);
                autofilledMap = journal.GetGooglePhotosManualSelectionsWithAutofilled();
            }
            catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
            {
                autofilledMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            }
        }

        var rowByKey = new Dictionary<string, ManifestSearchRow>(StringComparer.OrdinalIgnoreCase);
        var rowByPath = new Dictionary<string, ManifestSearchRow>(StringComparer.OrdinalIgnoreCase);
        if (autofilledMap.Count > 0 && catalogReader.HasArchiveOrCatalog(root.RootPath))
        {
            try
            {
                foreach (ManifestSearchRow row in catalogReader.ReadLibrarySearchRows(root.RootPath))
                {
                    rowByKey.TryAdd(SelectionKeyOf(row), row);
                    rowByPath.TryAdd(NormalizeRelative(row.RelativePath), row);
                }
            }
            catch (FileNotFoundException)
            {
            }
        }

        var keys = new List<string>(autofilledMap.Count);
        var items = new List<object>(autofilledMap.Count);
        foreach ((string rawKey, bool isAutofilled) in autofilledMap.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            string key = NormalizePendingKey(rawKey);
            keys.Add(key);

            ManifestSearchRow? row = null;
            if (!rowByKey.TryGetValue(key, out row))
            {
                rowByPath.TryGetValue(key, out row);
            }

            string rel = row is not null ? NormalizeRelative(row.RelativePath) : key;
            MediaType mediaType = MediaTypeClassifier.Classify(rel);
            long sizeBytes = row?.SizeBytes ?? 0;

            items.Add(new
            {
                selectionKey = row is not null ? SelectionKeyOf(row) : key,
                key,
                rootId = ResolveItemRootId(registry, row?.ArchiveRoot, root.Id),
                relativePath = rel,
                fileName = Path.GetFileName(rel),
                mediaType = mediaType.ToString().ToLowerInvariant(),
                capturedAt = row?.CapturedAt,
                sizeBytes,
                sizeText = ByteSize.Humanize(sizeBytes),
                isOffline = row is not null && row.Availability != ReplicaState.Available,
                isAutofilled
            });
        }

        return new
        {
            libraryId = root.Id,
            count = keys.Count,
            autoCompletedCount,
            keys,
            items
        };
    }

    private static readonly HashSet<string> LiveStillExts = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".jpg", ".jpeg" };
    private static readonly HashSet<string> RawExts = new(StringComparer.OrdinalIgnoreCase) { ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2" };

    private static string[] ResolveSmartBindingSiblings(string rootPath, string[] addedKeys, ServerPreferences prefs)
    {
        if (!prefs.AutoCompleteLivePair && !prefs.AutoCompleteAaeSidecar && !prefs.AutoCompleteRawJpg)
        {
            return [];
        }

        var existingSet = new HashSet<string>(addedKeys, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (string key in addedKeys)
        {
            // Relative path keys use '/' separators; skip opaque non-path keys.
            if (key.StartsWith("mid:", StringComparison.OrdinalIgnoreCase)) continue;
            string rel = key.Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.Combine(rootPath, rel);
            string? dir = Path.GetDirectoryName(fullPath);
            string stem = Path.GetFileNameWithoutExtension(fullPath);
            string ext = Path.GetExtension(fullPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(stem) || !Directory.Exists(dir)) continue;

            var candidateExts = new List<string>();
            if (prefs.AutoCompleteLivePair)
            {
                if (LiveStillExts.Contains(ext)) candidateExts.Add(".mov");
                else if (ext.Equals(".mov", StringComparison.OrdinalIgnoreCase)) candidateExts.AddRange([".heic", ".jpg", ".jpeg"]);
            }
            if (prefs.AutoCompleteAaeSidecar && !ext.Equals(".aae", StringComparison.OrdinalIgnoreCase))
            {
                candidateExts.Add(".aae");
            }
            if (prefs.AutoCompleteRawJpg)
            {
                if (RawExts.Contains(ext)) candidateExts.AddRange([".jpg", ".jpeg", ".heic"]);
                else if (LiveStillExts.Contains(ext)) candidateExts.AddRange(RawExts);
            }

            if (candidateExts.Count == 0) continue;

            try
            {
                foreach (string siblingFull in Directory.EnumerateFiles(dir, stem + ".*"))
                {
                    string sibExt = Path.GetExtension(siblingFull);
                    if (!candidateExts.Any(e => e.Equals(sibExt, StringComparison.OrdinalIgnoreCase))) continue;
                    string sibRel = Path.GetRelativePath(rootPath, siblingFull).Replace('\\', '/');
                    if (existingSet.Add(sibRel))
                    {
                        result.Add(sibRel);
                    }
                }
            }
            catch
            {
                // Ignore unreadable directory during sibling scan.
            }
        }

        return result.ToArray();
    }

    private static string ResolveLibraryGroupId(string rootPath, string fallbackRootId)
    {
        try
        {
            string libJson = Path.Combine(rootPath, TransferJournal.MetadataFolderName, "library.json");
            if (File.Exists(libJson))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(libJson));
                if (doc.RootElement.TryGetProperty("libraryId", out var prop)
                    || doc.RootElement.TryGetProperty("LibraryId", out prop))
                {
                    string? id = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(id)) return id;
                }
            }
        }
        catch
        {
            // Fall back to root id when library metadata is unavailable.
        }

        return fallbackRootId;
    }

    private static string ResolveItemRootId(LibraryRootRegistry registry, string? archiveRoot, string fallbackRootId)
    {
        if (string.IsNullOrWhiteSpace(archiveRoot)) return fallbackRootId;
        foreach (LibraryRoot candidate in registry.All)
        {
            if (SameRootPath(candidate.RootPath, archiveRoot))
            {
                return candidate.Id;
            }
        }

        return fallbackRootId;
    }

    public sealed record UpdatePendingListRequest(
        string[]? Add = null,
        string[]? Remove = null,
        bool Clear = false);
}
