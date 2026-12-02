#pragma warning disable CS1591
using Microsoft.Data.Sqlite;
using PicHarbor.Core.Journal;

namespace PicHarbor.Core.Device;

public enum DeviceVerifyState
{
    Matched,
    CodeMissing,
    CodeUnknown,
    LegacyMigrationRequired
}

public sealed record BoundDeviceSummary(
    string Udid,
    string? DeviceCode,
    string Name,
    string Model,
    string Platform,
    string ArchiveFolder,
    bool IsTemporary,
    string? LegacyPhCode);

public sealed record DeviceVerifyResult(
    DeviceVerifyState State,
    string? DeviceCode,
    string? LegacyPhCode,
    string NormalizedModel,
    BoundDeviceSummary? MatchedDevice,
    IReadOnlyList<BoundDeviceSummary> SameModelDevices,
    bool SameModelWarning);

public sealed record DeviceBindResult(
    bool Ok,
    bool SameModelWarning,
    string DeviceCode,
    string Udid,
    string ArchiveFolder,
    bool MergedFromTemporary,
    bool MigratedFromLegacyPh,
    IReadOnlyList<BoundDeviceSummary> SameModelDevices);

/// <summary>
/// Manages deterministic 6-char device-code identity records, verification, legacy PH-code migration,
/// and temporary-device bucket promotion/merging on top of the existing <c>devices</c> table.
/// </summary>
public static class DeviceIdentityService
{
    public static void EnsureSchema(SqliteConnection connection)
    {
        EnsureColumn(connection, "devices", "device_code", "TEXT");
        EnsureColumn(connection, "devices", "identity_input_hash", "TEXT");
        EnsureColumn(connection, "devices", "legacy_ph_code", "TEXT");
        EnsureColumn(connection, "devices", "is_temporary", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(connection, "devices", "bound_at", "TEXT");
    }

    public static IReadOnlyList<BoundDeviceSummary> ListDevices(string archiveRoot)
    {
        string dbPath = TransferJournal.ResolveDatabasePath(archiveRoot);
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using SqliteConnection conn = OpenConnection(dbPath);
        EnsureSchema(conn);
        return ReadAllDevices(conn);
    }

    public static DeviceVerifyResult VerifyIdentity(
        string archiveRoot,
        string platform,
        string model,
        string? rawIdentityFileContent,
        string? deviceCodeHint = null,
        string? udidHint = null)
    {
        string normModel = DeviceCodeIdentity.NormalizeModelCode(model);
        IReadOnlyList<BoundDeviceSummary> all = ListDevices(archiveRoot);
        List<BoundDeviceSummary> sameModelBound = all
            .Where(d => !d.IsTemporary && string.Equals(DeviceCodeIdentity.NormalizeModelCode(d.Model), normModel, StringComparison.OrdinalIgnoreCase))
            .ToList();

        ParsedIdentityFile parsed = DeviceCodeIdentity.ParseIdentityFile(rawIdentityFileContent);
        string? code = DeviceCodeIdentity.IsValidDeviceCode(deviceCodeHint)
            ? deviceCodeHint!.Trim().ToUpperInvariant()
            : parsed.DeviceCode;

        if (parsed.Kind == IdentityFileKind.LegacyPhCode && string.IsNullOrEmpty(code))
        {
            BoundDeviceSummary? legacyMatch = all.FirstOrDefault(d =>
                string.Equals(d.LegacyPhCode, parsed.LegacyPhCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(d.Udid, udidHint, StringComparison.OrdinalIgnoreCase));
            return new DeviceVerifyResult(
                DeviceVerifyState.LegacyMigrationRequired,
                null,
                parsed.LegacyPhCode,
                normModel,
                legacyMatch,
                sameModelBound,
                false);
        }

        if (string.IsNullOrEmpty(code))
        {
            return new DeviceVerifyResult(
                DeviceVerifyState.CodeMissing,
                null,
                null,
                normModel,
                null,
                sameModelBound,
                sameModelBound.Count > 0);
        }

        BoundDeviceSummary? matched = all.FirstOrDefault(d =>
            !d.IsTemporary && string.Equals(d.DeviceCode, code, StringComparison.OrdinalIgnoreCase));
        if (matched is not null)
        {
            return new DeviceVerifyResult(
                DeviceVerifyState.Matched,
                code,
                matched.LegacyPhCode,
                normModel,
                matched,
                sameModelBound,
                false);
        }

        return new DeviceVerifyResult(
            DeviceVerifyState.CodeUnknown,
            code,
            null,
            normModel,
            null,
            sameModelBound,
            sameModelBound.Count > 0);
    }

    public static BoundDeviceSummary EnsureTemporaryDevice(string archiveRoot, string platform, string model)
    {
        string normPlatform = string.IsNullOrWhiteSpace(platform) ? "android" : platform.Trim().ToLowerInvariant();
        string normModel = DeviceCodeIdentity.NormalizeModelCode(model);
        string tempUdid = DeviceCodeIdentity.BuildTemporaryBucketId(normPlatform, normModel);
        string folder = $"_temp_{normModel}";

        using TransferJournal journal = TransferJournal.Open(archiveRoot);
        string dbPath = TransferJournal.ResolveDatabasePath(archiveRoot);
        using SqliteConnection conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        string now = DateTimeOffset.UtcNow.ToString("O");
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO devices (udid, name, model, device_type, archive_folder, is_temporary, first_seen, last_seen)
            VALUES ($udid, $name, $model, $platform, $folder, 1, $now, $now)
            ON CONFLICT(udid) DO UPDATE SET
                last_seen = $now,
                is_temporary = 1;
            """;
        cmd.Parameters.AddWithValue("$udid", tempUdid);
        cmd.Parameters.AddWithValue("$name", $"{normModel} (Temp)");
        cmd.Parameters.AddWithValue("$model", normModel);
        cmd.Parameters.AddWithValue("$platform", normPlatform);
        cmd.Parameters.AddWithValue("$folder", folder);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();

        return new BoundDeviceSummary(tempUdid, null, $"{normModel} (Temp)", normModel, normPlatform, folder, true, null);
    }

    public static DeviceBindResult BindOrPromoteDevice(
        string archiveRoot,
        string platform,
        string model,
        DeviceCodeDerivation derivation,
        bool confirmNewOnSameModel = false,
        string? legacyUdid = null,
        string? legacyPhCode = null,
        string? tempUdid = null,
        string? displayName = null)
    {
        string normPlatform = string.IsNullOrWhiteSpace(platform) ? "android" : platform.Trim().ToLowerInvariant();
        string normModel = DeviceCodeIdentity.NormalizeModelCode(model);

        using TransferJournal ensureInit = TransferJournal.Open(archiveRoot);
        string dbPath = TransferJournal.ResolveDatabasePath(archiveRoot);
        using SqliteConnection conn = OpenConnection(dbPath);
        EnsureSchema(conn);

        List<BoundDeviceSummary> all = ReadAllDevices(conn);
        BoundDeviceSummary? existingByCode = all.FirstOrDefault(d =>
            !d.IsTemporary && string.Equals(d.DeviceCode, derivation.DeviceCode, StringComparison.OrdinalIgnoreCase));

        List<BoundDeviceSummary> sameModelOthers = all
            .Where(d => !d.IsTemporary
                && !string.Equals(d.DeviceCode, derivation.DeviceCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(DeviceCodeIdentity.NormalizeModelCode(d.Model), normModel, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(legacyUdid) || !string.Equals(d.Udid, legacyUdid, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (existingByCode is null && sameModelOthers.Count > 0 && !confirmNewOnSameModel)
        {
            return new DeviceBindResult(
                Ok: false,
                SameModelWarning: true,
                DeviceCode: derivation.DeviceCode,
                Udid: "",
                ArchiveFolder: "",
                MergedFromTemporary: false,
                MigratedFromLegacyPh: false,
                SameModelDevices: sameModelOthers);
        }

        string now = DateTimeOffset.UtcNow.ToString("O");
        bool mergedTemp = false;
        bool migratedLegacy = false;

        // 1. Legacy PH-code record migration
        if (!string.IsNullOrWhiteSpace(legacyUdid) && existingByCode is null)
        {
            BoundDeviceSummary? legacy = all.FirstOrDefault(d => string.Equals(d.Udid, legacyUdid, StringComparison.OrdinalIgnoreCase));
            if (legacy is not null)
            {
                string folder = string.IsNullOrWhiteSpace(legacy.ArchiveFolder)
                    ? ResolveArchiveFolderName(all, normModel, derivation.DeviceCode, legacy.Udid)
                    : legacy.ArchiveFolder;
                using SqliteCommand upd = conn.CreateCommand();
                upd.CommandText = """
                    UPDATE devices
                    SET device_code = $code,
                        identity_input_hash = $hash,
                        legacy_ph_code = COALESCE($legacyPh, legacy_ph_code, hardware_serial),
                        is_temporary = 0,
                        archive_folder = COALESCE(archive_folder, $folder),
                        bound_at = $now,
                        last_seen = $now
                    WHERE udid = $udid;
                    """;
                upd.Parameters.AddWithValue("$code", derivation.DeviceCode);
                upd.Parameters.AddWithValue("$hash", derivation.InputHash);
                upd.Parameters.AddWithValue("$legacyPh", (object?)legacyPhCode ?? DBNull.Value);
                upd.Parameters.AddWithValue("$folder", folder);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$udid", legacy.Udid);
                upd.ExecuteNonQuery();

                existingByCode = legacy with { DeviceCode = derivation.DeviceCode, ArchiveFolder = folder, IsTemporary = false };
                migratedLegacy = true;
            }
        }

        // 2. Existing bound device match or create new bound device
        string targetUdid;
        string targetFolder;
        if (existingByCode is not null)
        {
            targetUdid = existingByCode.Udid;
            targetFolder = string.IsNullOrWhiteSpace(existingByCode.ArchiveFolder) ? normModel : existingByCode.ArchiveFolder;
        }
        else
        {
            targetUdid = $"{normPlatform}:{derivation.DeviceCode}";
            targetFolder = ResolveArchiveFolderName(all, normModel, derivation.DeviceCode, excludeUdid: tempUdid);
            string name = string.IsNullOrWhiteSpace(displayName) ? normModel : displayName.Trim();

            using SqliteCommand ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT INTO devices (udid, name, model, device_type, hardware_serial, archive_folder, device_code, identity_input_hash, legacy_ph_code, is_temporary, bound_at, first_seen, last_seen)
                VALUES ($udid, $name, $model, $platform, $code, $folder, $code, $hash, $legacyPh, 0, $now, $now, $now)
                ON CONFLICT(udid) DO UPDATE SET
                    device_code = $code,
                    identity_input_hash = $hash,
                    archive_folder = COALESCE(archive_folder, $folder),
                    is_temporary = 0,
                    bound_at = $now,
                    last_seen = $now;
                """;
            ins.Parameters.AddWithValue("$udid", targetUdid);
            ins.Parameters.AddWithValue("$name", name);
            ins.Parameters.AddWithValue("$model", normModel);
            ins.Parameters.AddWithValue("$platform", normPlatform);
            ins.Parameters.AddWithValue("$folder", targetFolder);
            ins.Parameters.AddWithValue("$code", derivation.DeviceCode);
            ins.Parameters.AddWithValue("$hash", derivation.InputHash);
            ins.Parameters.AddWithValue("$legacyPh", (object?)legacyPhCode ?? DBNull.Value);
            ins.Parameters.AddWithValue("$now", now);
            ins.ExecuteNonQuery();
        }

        // 3. Promote/merge temporary bucket if present
        string effectiveTempUdid = !string.IsNullOrWhiteSpace(tempUdid)
            ? tempUdid
            : DeviceCodeIdentity.BuildTemporaryBucketId(normPlatform, normModel);

        BoundDeviceSummary? tempRow = all.FirstOrDefault(d =>
            d.IsTemporary && string.Equals(d.Udid, effectiveTempUdid, StringComparison.OrdinalIgnoreCase));
        if (tempRow is not null && !string.Equals(tempRow.Udid, targetUdid, StringComparison.OrdinalIgnoreCase))
        {
            MergeTemporaryBucket(conn, archiveRoot, tempRow, targetUdid, targetFolder);
            mergedTemp = true;
        }

        return new DeviceBindResult(
            Ok: true,
            SameModelWarning: false,
            DeviceCode: derivation.DeviceCode,
            Udid: targetUdid,
            ArchiveFolder: targetFolder,
            MergedFromTemporary: mergedTemp,
            MigratedFromLegacyPh: migratedLegacy,
            SameModelDevices: sameModelOthers);
    }

    /// <summary>
    /// First bound device of a model uses plain <c>model</c>; a second bound device of the same model uses <c>model-deviceCode</c>.
    /// </summary>
    public static string ResolveArchiveFolderName(
        IReadOnlyList<BoundDeviceSummary> existingDevices,
        string normalizedModel,
        string deviceCode,
        string? excludeUdid = null)
    {
        bool plainModelTaken = existingDevices.Any(d =>
            !d.IsTemporary
            && !string.Equals(d.Udid, excludeUdid, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(d.ArchiveFolder, normalizedModel, StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(d.ArchiveFolder)
                    && string.Equals(DeviceCodeIdentity.NormalizeModelCode(d.Model), normalizedModel, StringComparison.OrdinalIgnoreCase))));

        return plainModelTaken ? $"{normalizedModel}-{deviceCode}" : normalizedModel;
    }

    private static void MergeTemporaryBucket(
        SqliteConnection conn,
        string archiveRoot,
        BoundDeviceSummary tempRow,
        string targetUdid,
        string targetFolder)
    {
        using SqliteTransaction tx = conn.BeginTransaction();

        string[] tablesWithUdid = ["backup_sessions", "files", "transfer_history", "deleted_exclusions"];
        foreach (string table in tablesWithUdid)
        {
            if (!TableHasColumn(conn, tx, table, "device_udid") && !TableHasColumn(conn, tx, table, "udid"))
            {
                continue;
            }

            string col = TableHasColumn(conn, tx, table, "device_udid") ? "device_udid" : "udid";
            using SqliteCommand upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = $"UPDATE {table} SET {col} = $target WHERE {col} = $temp;";
            upd.Parameters.AddWithValue("$target", targetUdid);
            upd.Parameters.AddWithValue("$temp", tempRow.Udid);
            upd.ExecuteNonQuery();
        }

        // Move physical files from temporary folder into target device folder (content-hash dedup if target exists).
        string tempDir = Path.Combine(archiveRoot, tempRow.ArchiveFolder);
        string targetDir = Path.Combine(archiveRoot, targetFolder);
        if (Directory.Exists(tempDir) && !string.Equals(tempDir, targetDir, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(targetDir);
            foreach (string srcFile in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
            {
                string relUnderTemp = Path.GetRelativePath(tempDir, srcFile);
                string dstFile = Path.Combine(targetDir, relUnderTemp);
                string? dstParent = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstParent))
                {
                    Directory.CreateDirectory(dstParent);
                }

                if (!File.Exists(dstFile))
                {
                    File.Move(srcFile, dstFile);
                }
                else
                {
                    // Same relative destination already exists; remove duplicate temporary copy if identical length.
                    if (new FileInfo(srcFile).Length == new FileInfo(dstFile).Length)
                    {
                        File.Delete(srcFile);
                    }
                }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(tempDir).Any())
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of empty temporary folder.
            }
        }

        // Remove temporary device row once merged.
        using SqliteCommand del = conn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM devices WHERE udid = $temp;";
        del.Parameters.AddWithValue("$temp", tempRow.Udid);
        del.ExecuteNonQuery();

        tx.Commit();
    }

    private static List<BoundDeviceSummary> ReadAllDevices(SqliteConnection conn)
    {
        var list = new List<BoundDeviceSummary>();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT udid,
                   COALESCE(device_code, ''),
                   COALESCE(name, ''),
                   COALESCE(model, ''),
                   COALESCE(device_type, 'android'),
                   COALESCE(archive_folder, ''),
                   COALESCE(is_temporary, 0),
                   COALESCE(legacy_ph_code, '')
            FROM devices
            ORDER BY last_seen DESC;
            """;

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string udid = reader.GetString(0);
            string code = reader.GetString(1);
            string name = reader.GetString(2);
            string model = reader.GetString(3);
            string platform = reader.GetString(4);
            string folder = reader.GetString(5);
            bool isTemp = reader.GetInt64(6) != 0 || DeviceCodeIdentity.IsTemporaryDeviceId(udid);
            string legacyPh = reader.GetString(7);

            list.Add(new BoundDeviceSummary(
                Udid: udid,
                DeviceCode: string.IsNullOrWhiteSpace(code) ? null : code,
                Name: name,
                Model: model,
                Platform: platform,
                ArchiveFolder: folder,
                IsTemporary: isTemp,
                LegacyPhCode: string.IsNullOrWhiteSpace(legacyPh) ? null : legacyPh));
        }

        return list;
    }

    private static SqliteConnection OpenConnection(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        conn.CreateFunction("picharbor_writer_version", () => TransferJournal.SchemaVersion, isDeterministic: true);
        return conn;
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string ddl)
    {
        if (TableHasColumn(conn, null, table, column))
        {
            return;
        }

        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {ddl};";
        cmd.ExecuteNonQuery();
    }

    private static bool TableHasColumn(SqliteConnection conn, SqliteTransaction? tx, string table, string column)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"PRAGMA table_info({table});";
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
