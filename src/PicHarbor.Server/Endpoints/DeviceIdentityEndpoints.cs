using System.Text;
using FluentFTP;
using Microsoft.Data.Sqlite;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Storage;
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

        app.MapGet("/api/libraries/{libraryId}/devices/{udid}/sessions/{sessionId}/files", (
            string libraryId,
            string udid,
            string sessionId,
            string? q,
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

            string dbPath = TransferJournal.ResolveDatabasePath(root.RootPath);
            if (!File.Exists(dbPath))
            {
                return Results.Ok(new { sessionId, udid, items = Array.Empty<object>() });
            }

            var items = new List<object>();
            var csb = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();

            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT relative_path, COALESCE(size_bytes, 0), COALESCE(status, 'copied'), COALESCE(recorded_at, '')
                FROM transfer_history
                WHERE session_id = $sid
                ORDER BY id DESC
                LIMIT 500;
                """;
            cmd.Parameters.AddWithValue("$sid", sessionId);

            try
            {
                using SqliteDataReader reader = cmd.ExecuteReader();
                string filter = q?.Trim() ?? "";
                while (reader.Read())
                {
                    string rel = reader.GetString(0);
                    if (!string.IsNullOrEmpty(filter) && !rel.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    long sizeBytes = reader.GetInt64(1);
                    items.Add(new
                    {
                        relativePath = rel,
                        fileName = Path.GetFileName(rel),
                        sizeBytes,
                        sizeText = ByteSize.Humanize(sizeBytes),
                        status = reader.GetString(2),
                        recordedAt = reader.GetString(3)
                    });
                }
            }
            catch
            {
                // Older DB schemas without transfer_history return empty list gracefully.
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
        return registry.GetPrimary();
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
            using var client = new AsyncFtpClient(host, user, pass, port);
            client.Config.ConnectTimeout = 5000;
            client.Config.ReadTimeout = 5000;
            await client.Connect(ct);

            string[] candidatePaths = [$"/{DeviceCodeIdentity.IdentityFileName}", $"/DCIM/{DeviceCodeIdentity.IdentityFileName}"];
            foreach (string remote in candidatePaths)
            {
                if (await client.FileExists(remote, ct))
                {
                    byte[]? bytes = await client.DownloadBytes(remote, ct);
                    if (bytes is { Length: > 0 })
                    {
                        return Encoding.UTF8.GetString(bytes);
                    }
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
            using var client = new AsyncFtpClient(host, user, pass, port);
            client.Config.ConnectTimeout = 8000;
            client.Config.ReadTimeout = 8000;
            await client.Connect(ct);
            steps.Add(new { step = "connect", ok = true });

            string remotePath = $"/{DeviceCodeIdentity.IdentityFileName}";
            bool existed = await client.FileExists(remotePath, ct);
            steps.Add(new { step = "read", ok = true, existed });

            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            FtpStatus status = await client.UploadBytes(bytes, remotePath, FtpRemoteExists.Overwrite, createRemoteDir: false, token: ct);
            if (status != FtpStatus.Success)
            {
                steps.Add(new { step = "write", ok = false });
                return (false, "FTP upload returned failure.", steps);
            }
            steps.Add(new { step = "write", ok = true });

            byte[]? readBack = await client.DownloadBytes(remotePath, ct);
            ParsedIdentityFile parsed = DeviceCodeIdentity.ParseIdentityFile(readBack is not null ? Encoding.UTF8.GetString(readBack) : null);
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

    public sealed record TemporaryDeviceRequest(string? LibraryId, string Platform, string? Model = null);
    public sealed record RenameDeviceRequest(string? Name);
}
