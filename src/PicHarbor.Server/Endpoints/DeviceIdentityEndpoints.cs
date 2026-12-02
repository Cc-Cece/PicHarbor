using Microsoft.Data.Sqlite;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Util;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public static class DeviceIdentityEndpoints
{
    public static void MapDeviceIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/libraries/{libraryId}/devices/identities", (
            string libraryId,
            LibraryRootRegistry registry) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }
            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            IReadOnlyList<BoundDeviceSummary> devices = DeviceIdentityService.ListDevices(root.RootPath);
            return Results.Ok(new { libraryId = root.Id, devices });
        });

        app.MapPost("/api/devices/identity/verify", async (
            VerifyDeviceIdentityRequest? body,
            LibraryRootRegistry registry,
            ServerSettingsStore settingsStore,
            CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Platform))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Platform is required.");
            }

            LibraryRoot? root = ResolveRoot(registry, body.LibraryId);
            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Target library not found.");
            }
            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            string? rawFile = body.RawIdentityContent;
            if (rawFile is null && !string.IsNullOrWhiteSpace(body.Host))
            {
                string password = ResolveFtpPassword(body.Host, body.Password, settingsStore);
                rawFile = await TryReadFtpIdentityFileAsync(
                    body.Host.Trim(),
                    body.Port > 0 ? body.Port : 2121,
                    string.IsNullOrWhiteSpace(body.Username) ? "anonymous" : body.Username.Trim(),
                    password,
                    ct);
            }

            DeviceVerifyResult result = DeviceIdentityService.VerifyIdentity(
                root.RootPath,
                body.Platform,
                body.Model ?? "UNKNOWN",
                rawFile,
                body.DeviceCodeHint,
                body.UdidHint);

            return Results.Ok(new
            {
                state = result.State switch
                {
                    DeviceVerifyState.Matched => "matched",
                    DeviceVerifyState.CodeMissing => "code_missing",
                    DeviceVerifyState.CodeUnknown => "code_unknown",
                    DeviceVerifyState.LegacyMigrationRequired => "legacy_migration_required",
                    _ => "code_missing"
                },
                deviceCode = result.DeviceCode,
                legacyPhCode = result.LegacyPhCode,
                normalizedModel = result.NormalizedModel,
                matchedDevice = result.MatchedDevice,
                sameModelDevices = result.SameModelDevices,
                sameModelWarning = result.SameModelWarning
            });
        });

        app.MapPost("/api/devices/identity/preview", (PreviewDeviceIdentityRequest? body) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Platform))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Platform is required.");
            }

            string platform = body.Platform.Trim().ToLowerInvariant();
            string model = string.IsNullOrWhiteSpace(body.Model) ? "UNKNOWN" : body.Model.Trim();
            try
            {
                DeviceCodeDerivation derivation = platform == "iphone"
                    ? DeviceCodeIdentity.DeriveIPhoneCode(body.AppleSerial ?? "")
                    : DeviceCodeIdentity.DeriveAndroidCode(model, body.PhoneNumber ?? "");
                return Results.Ok(new
                {
                    deviceCode = derivation.DeviceCode,
                    normalizedModel = DeviceCodeIdentity.NormalizeModelCode(model),
                    phoneLast4 = platform == "iphone" ? "" : DeviceCodeIdentity.GetPhoneLastFour(body.PhoneNumber)
                });
            }
            catch (ArgumentException ex)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_IDENTITY_INPUT", ex.Message);
            }
        });

        app.MapPost("/api/devices/identity/bind", async (
            BindDeviceIdentityRequest? body,
            LibraryRootRegistry registry,
            ServerSettingsStore settingsStore,
            CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Platform))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Platform is required.");
            }

            LibraryRoot? root = ResolveRoot(registry, body.LibraryId);
            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Target library not found.");
            }
            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            string platform = body.Platform.Trim().ToLowerInvariant();
            string model = string.IsNullOrWhiteSpace(body.Model) ? "UNKNOWN" : body.Model.Trim();

            DeviceCodeDerivation derivation;
            try
            {
                derivation = platform == "iphone"
                    ? DeviceCodeIdentity.DeriveIPhoneCode(body.AppleSerial ?? "")
                    : DeviceCodeIdentity.DeriveAndroidCode(model, body.PhoneNumber ?? "");
            }
            catch (ArgumentException ex)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_IDENTITY_INPUT", ex.Message);
            }

            DeviceBindResult bind = DeviceIdentityService.BindOrPromoteDevice(
                root.RootPath,
                platform,
                model,
                derivation,
                confirmNewOnSameModel: body.ConfirmNewOnSameModel,
                legacyUdid: body.LegacyUdid,
                legacyPhCode: body.LegacyPhCode,
                tempUdid: body.TempUdid,
                displayName: body.DisplayName);

            if (bind.SameModelWarning)
            {
                return Results.Ok(new
                {
                    ok = false,
                    sameModelWarning = true,
                    deviceCode = bind.DeviceCode,
                    sameModelDevices = bind.SameModelDevices
                });
            }

            var steps = new List<object>();
            if (body.WriteToFtp && !string.IsNullOrWhiteSpace(body.Host))
            {
                string password = ResolveFtpPassword(body.Host, body.Password, settingsStore);
                string payload = DeviceCodeIdentity.SerializeIdentityFile(new DeviceIdentityFilePayload(
                    Version: 2,
                    DeviceCode: bind.DeviceCode,
                    Platform: platform,
                    Model: DeviceCodeIdentity.NormalizeModelCode(model),
                    BoundAt: DateTimeOffset.UtcNow));

                (bool ftpOk, string? ftpError, List<object> ftpSteps) = await WriteAndVerifyFtpIdentityFileAsync(
                    body.Host.Trim(),
                    body.Port > 0 ? body.Port : 2121,
                    string.IsNullOrWhiteSpace(body.Username) ? "anonymous" : body.Username.Trim(),
                    password,
                    payload,
                    bind.DeviceCode,
                    ct);
                steps.AddRange(ftpSteps);
                if (!ftpOk)
                {
                    return ApiError.Result(StatusCodes.Status502BadGateway, "ANDROID_FTP_ERROR", ftpError ?? "Failed to write identity file to phone.");
                }
            }

            return Results.Ok(new
            {
                ok = true,
                sameModelWarning = false,
                deviceCode = bind.DeviceCode,
                udid = bind.Udid,
                archiveFolder = bind.ArchiveFolder,
                mergedFromTemporary = bind.MergedFromTemporary,
                migratedFromLegacyPh = bind.MigratedFromLegacyPh,
                steps
            });
        });

        app.MapPost("/api/devices/identity/temporary", (
            TemporaryDeviceRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Platform))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Platform is required.");
            }

            LibraryRoot? root = ResolveRoot(registry, body.LibraryId);
            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Target library not found.");
            }
            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            BoundDeviceSummary temp = DeviceIdentityService.EnsureTemporaryDevice(
                root.RootPath,
                body.Platform,
                body.Model ?? "UNKNOWN");

            return Results.Ok(new { device = temp });
        });

        app.MapPut("/api/libraries/{libraryId}/devices/{udid}", (
            string libraryId,
            string udid,
            RenameDeviceRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Name))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Device name is required.");
            }

            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }
            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            string trimmed = body.Name.Trim();
            using TransferJournal journal = TransferJournal.Open(root.RootPath);
            if (journal.IsDeviceNameTakenByOther(trimmed, udid))
            {
                return ApiError.Result(StatusCodes.Status409Conflict, "DEVICE_NAME_TAKEN", "Another device already uses this name.");
            }

            bool updated = journal.UpdateDeviceName(udid, trimmed);
            if (!updated)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "DEVICE_NOT_FOUND", "Device not found.");
            }

            return Results.Ok(new { udid, name = trimmed });
        });

        app.MapGet("/api/libraries/{libraryId}/devices/{udid}/sessions/{sessionId}/files", async (
            string libraryId,
            string udid,
            string sessionId,
            string? q,
            string? storageId,
            LibraryRootRegistry registry) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }
            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            if (!long.TryParse(sessionId, out long parsedSessionId))
            {
                return Results.Ok(new { sessionId, udid, items = Array.Empty<object>() });
            }

            var items = new List<object>();
            try
            {
                IReadOnlyList<BackupHistoryItemRecord> records = await ArchiveRepository
                    .GetBackupHistoryItemsAsync(root.RootPath, parsedSessionId, string.IsNullOrWhiteSpace(storageId) ? null : storageId.Trim())
                    .ConfigureAwait(false);
                string filter = q?.Trim() ?? "";
                foreach (BackupHistoryItemRecord r in records)
                {
                    string fileName = Path.GetFileName(r.DestPath);
                    if (!string.IsNullOrEmpty(filter)
                        && !fileName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !r.DestPath.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !r.DeviceSourcePath.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    items.Add(new
                    {
                        fileName,
                        deviceSourcePath = r.DeviceSourcePath,
                        destPath = r.DestPath,
                        relativePath = r.DestPath,
                        sizeBytes = r.FileSize,
                        sizeText = ByteSize.Humanize(r.FileSize),
                        transferredAt = r.TransferredAt,
                        mediaType = r.MediaType
                    });
                }
            }
            catch
            {
                // Older DB schemas without backup_history return empty list gracefully.
            }

            return Results.Ok(new { sessionId, udid, items });
        });

        app.MapGet("/api/devices/iphone/archive-folder-check", (
            string? libraryId,
            string? folder,
            string? excludeUdid,
            LibraryRootRegistry registry) =>
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Folder name is required.");
            }

            LibraryRoot? root = ResolveRoot(registry, libraryId);
            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Target library not found.");
            }
            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            string trimmed = folder.Trim();
            bool taken = false;
            string dbPath = TransferJournal.ResolveDatabasePath(root.RootPath);
            if (File.Exists(dbPath))
            {
                using TransferJournal journal = TransferJournal.OpenReadOnly(root.RootPath);
                taken = journal.IsDeviceArchiveFolderTakenByOther(trimmed, excludeUdid);
            }

            return Results.Ok(new { folder = trimmed, available = !taken });
        });
    }

    private static LibraryRoot? ResolveRoot(LibraryRootRegistry registry, string? libraryId)
    {
        if (!string.IsNullOrWhiteSpace(libraryId) && registry.TryGet(libraryId, out LibraryRoot? found))
        {
            return found;
        }
        return registry.GetPrimaryRoot();
    }

    private static string ResolveFtpPassword(string host, string? explicitPassword, ServerSettingsStore settingsStore)
    {
        if (!string.IsNullOrEmpty(explicitPassword)) return explicitPassword;
        ServerPreferences prefs = settingsStore.Snapshot().Preferences ?? new ServerPreferences();
        if (string.Equals(prefs.AndroidFtpHost?.Trim(), host.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return settingsStore.GetAndroidFtpPassword();
        }
        return "";
    }

    private static async Task<string?> TryReadFtpIdentityFileAsync(string host, int port, string user, string pass, CancellationToken ct)
    {
        try
        {
            using var client = new SimpleFtpClient();
            await client.ConnectAsync(host, port, user, pass, ct).ConfigureAwait(false);

            string[] candidatePaths = [$"/{DeviceCodeIdentity.IdentityFileName}", $"/DCIM/{DeviceCodeIdentity.IdentityFileName}"];
            foreach (string remote in candidatePaths)
            {
                string? content = await client.DownloadTextAsync(remote, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(content))
                {
                    return content;
                }
            }
        }
        catch
        {
            // Missing or unreadable identity file is treated as code_missing.
        }
        return null;
    }

    private static async Task<(bool Ok, string? Error, List<object> Steps)> WriteAndVerifyFtpIdentityFileAsync(
        string host,
        int port,
        string user,
        string pass,
        string payload,
        string expectedCode,
        CancellationToken ct)
    {
        var steps = new List<object>();
        try
        {
            using var client = new SimpleFtpClient();
            await client.ConnectAsync(host, port, user, pass, ct).ConfigureAwait(false);
            steps.Add(new { step = "connect", ok = true });

            string remotePath = $"/{DeviceCodeIdentity.IdentityFileName}";
            string? existing = await client.DownloadTextAsync(remotePath, ct).ConfigureAwait(false);
            steps.Add(new { step = "read", ok = true, existed = !string.IsNullOrWhiteSpace(existing) });

            await client.UploadTextAsync(remotePath, payload, ct).ConfigureAwait(false);
            steps.Add(new { step = "write", ok = true });

            string? readBack = await client.DownloadTextAsync(remotePath, ct).ConfigureAwait(false);
            ParsedIdentityFile parsed = DeviceCodeIdentity.ParseIdentityFile(readBack);
            bool verified = parsed.Kind == IdentityFileKind.DeviceCodeV2
                && string.Equals(parsed.DeviceCode, expectedCode, StringComparison.OrdinalIgnoreCase);
            steps.Add(new { step = "verify", ok = verified });
            return (verified, verified ? null : "Verification read-back mismatch.", steps);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, steps);
        }
    }

    public sealed record VerifyDeviceIdentityRequest(
        string? LibraryId,
        string Platform,
        string? Model = null,
        string? RawIdentityContent = null,
        string? DeviceCodeHint = null,
        string? UdidHint = null,
        string? Host = null,
        int Port = 2121,
        string? Username = null,
        string? Password = null);

    public sealed record BindDeviceIdentityRequest(
        string? LibraryId,
        string Platform,
        string? Model = null,
        string? PhoneNumber = null,
        string? AppleSerial = null,
        bool ConfirmNewOnSameModel = false,
        string? LegacyUdid = null,
        string? LegacyPhCode = null,
        string? TempUdid = null,
        string? DisplayName = null,
        bool WriteToFtp = false,
        string? Host = null,
        int Port = 2121,
        string? Username = null,
        string? Password = null);

    public sealed record PreviewDeviceIdentityRequest(
        string Platform,
        string? Model = null,
        string? PhoneNumber = null,
        string? AppleSerial = null);

    public sealed record TemporaryDeviceRequest(string? LibraryId, string Platform, string? Model = null);
    public sealed record RenameDeviceRequest(string? Name);
}
