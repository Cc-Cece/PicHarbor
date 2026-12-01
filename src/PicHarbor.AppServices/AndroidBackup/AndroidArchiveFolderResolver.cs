using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Storage;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Resolves and locks an Android device's archive subfolder using the 3-tier archive-first precedence
/// (explicit DB record -> legacy display-name folder -> backup-history inference -> one-time user prompt).
/// </summary>
public sealed class AndroidArchiveFolderResolver
{
    private readonly IArchiveDeviceRepository repository;
    private readonly IAndroidBackupDialogService dialogService;
    private readonly IStringLocalizer localizer;

    /// <summary>Creates a new <see cref="AndroidArchiveFolderResolver"/>.</summary>
    public AndroidArchiveFolderResolver(
        IArchiveDeviceRepository repository,
        IAndroidBackupDialogService dialogService,
        IStringLocalizer localizer)
    {
        this.repository = repository ?? throw new ArgumentNullException(nameof(repository));
        this.dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        this.localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
    }

    /// <summary>
    /// Ensures the archive folder name for <paramref name="deviceUid"/> is determined and locked.
    /// </summary>
    public async Task<AndroidArchiveFolderResolution> EnsureArchiveFolderAsync(
        string destinationPath,
        string deviceUid,
        string currentDeviceSubdir,
        string detectedDeviceModel,
        bool isAlreadyLocked,
        CancellationToken cancellationToken = default)
    {
        if (isAlreadyLocked && !string.IsNullOrWhiteSpace(currentDeviceSubdir))
        {
            return new AndroidArchiveFolderResolution(
                Confirmed: true,
                FolderName: currentDeviceSubdir,
                WasNewlyPrompted: false,
                InfoLogMessage: null);
        }

        bool archiveReady = !string.IsNullOrWhiteSpace(destinationPath) && Directory.Exists(destinationPath);
        if (archiveReady)
        {
            try
            {
                // Tier 1: Explicit archive_folder recorded in DB.
                string? stored = await repository
                    .GetDeviceArchiveFolderAsync(destinationPath, deviceUid)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(stored))
                {
                    return new AndroidArchiveFolderResolution(
                        Confirmed: true,
                        FolderName: stored,
                        WasNewlyPrompted: false,
                        InfoLogMessage: $"[INFO] 归档文件夹沿用既有记录：{stored}");
                }

                // Tier 2: Legacy device record without archive_folder column; adopt matching existing directory.
                string? storedName = await repository
                    .GetDeviceNameAsync(destinationPath, deviceUid)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(storedName))
                {
                    string candidate = LibraryStorageService.SanitizeDeviceFolderName(storedName);
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        Directory.Exists(Path.Combine(destinationPath, candidate)))
                    {
                        await repository
                            .SetDeviceArchiveFolderAsync(destinationPath, deviceUid, candidate)
                            .ConfigureAwait(false);
                        return new AndroidArchiveFolderResolution(
                            Confirmed: true,
                            FolderName: candidate,
                            WasNewlyPrompted: false,
                            InfoLogMessage: $"[INFO] 归档文件夹沿用既有目录：{candidate}");
                    }
                }

                // Tier 3: Display name changed; infer real archive folder from backed-up history paths.
                string? inferred = await repository
                    .InferDeviceArchiveFolderFromHistoryAsync(destinationPath, deviceUid)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(inferred))
                {
                    string inferredFolder = LibraryStorageService.SanitizeDeviceFolderName(inferred);
                    if (!string.IsNullOrWhiteSpace(inferredFolder) &&
                        Directory.Exists(Path.Combine(destinationPath, inferredFolder)))
                    {
                        await repository
                            .SetDeviceArchiveFolderAsync(destinationPath, deviceUid, inferredFolder)
                            .ConfigureAwait(false);
                        return new AndroidArchiveFolderResolution(
                            Confirmed: true,
                            FolderName: inferredFolder,
                            WasNewlyPrompted: false,
                            InfoLogMessage: $"[INFO] 归档文件夹由备份历史推导：{inferredFolder}");
                    }
                }
            }
            catch
            {
                // Fall back to prompting the user when reading archive DB fails.
            }
        }

        // New device: prompt user once to confirm archive folder name.
        string suggested = string.IsNullOrWhiteSpace(currentDeviceSubdir)
            ? (string.IsNullOrWhiteSpace(detectedDeviceModel) ? "Android" : detectedDeviceModel)
            : currentDeviceSubdir;

        string? confirmedName = await dialogService
            .PromptArchiveFolderAsync(
                suggested,
                name => ValidateArchiveFolderNameAsync(destinationPath, name, deviceUid),
                cancellationToken)
            .ConfigureAwait(false);

        if (confirmedName is null)
        {
            return new AndroidArchiveFolderResolution(
                Confirmed: false,
                FolderName: currentDeviceSubdir,
                WasNewlyPrompted: false,
                InfoLogMessage: null);
        }

        string sanitized = LibraryStorageService.SanitizeDeviceFolderName(confirmedName);
        if (archiveReady)
        {
            try
            {
                await repository
                    .SetDeviceArchiveFolderAsync(destinationPath, deviceUid, sanitized)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Non-fatal: Tier 2 will adopt the directory on next run.
            }
        }

        return new AndroidArchiveFolderResolution(
            Confirmed: true,
            FolderName: sanitized,
            WasNewlyPrompted: true,
            InfoLogMessage: $"[INFO] 归档文件夹已确定为 {sanitized}，之后不可更改。");
    }

    /// <summary>Validates that <paramref name="name"/> is a valid folder name not already used by another device.</summary>
    public async Task<string?> ValidateArchiveFolderNameAsync(
        string destinationPath,
        string name,
        string deviceUid)
    {
        string sanitized = LibraryStorageService.SanitizeDeviceFolderName(name);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return localizer.GetString("ArchiveFolderInvalid", "该名称不可用作文件夹名，请换一个。");
        }

        if (string.IsNullOrWhiteSpace(destinationPath) || !Directory.Exists(destinationPath))
        {
            return null;
        }

        try
        {
            bool taken = await repository
                .IsDeviceArchiveFolderTakenByOtherAsync(destinationPath, sanitized, deviceUid)
                .ConfigureAwait(false);

            return taken
                ? localizer.Format("FmtArchiveFolderTaken", "名称「{0}」已被另一台设备使用，请换一个。", sanitized)
                : null;
        }
        catch
        {
            return null;
        }
    }
}
