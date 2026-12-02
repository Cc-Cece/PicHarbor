using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Preflight;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;

namespace PicHarbor.Server.Tasks;

public sealed record IPhoneBackupExecutionRequest(
    string DestinationPath,
    string? DeviceSubdir,
    string? OrganizeScheme,
    bool GroupByDevice = false,
    Action<TaskTransferItem>? OnItemCompleted = null);

public sealed record IPhoneBackupExecutionResult(
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    bool WasCancelled);

public interface IIPhoneBackupRunner
{
    Task<IPhoneBackupExecutionResult> RunAsync(
        IPhoneBackupExecutionRequest request,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// Real iPhone USB (AFC) backup runner backed by <see cref="PreflightChecks"/>,
/// <see cref="AfcIPhoneClient"/>, <see cref="DcimEnumerator"/>, and <see cref="FileCopier"/>.
/// Uses <see cref="PicHarbor.Core.Platform.PlatformServices.IPhoneUsb"/> for cross-platform
/// <c>usbmuxd</c> probing and native library loading.
/// </summary>
public sealed class CoreIPhoneBackupRunner : IIPhoneBackupRunner
{
    private static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(30);

    public async Task<IPhoneBackupExecutionResult> RunAsync(
        IPhoneBackupExecutionRequest request,
        TransferPauseGate pauseGate,
        IProgress<ProgressSnapshot> progress,
        CancellationToken cancellationToken)
    {
        var preflight = new PreflightChecks();
        await preflight.EnsureDriverServiceReachableAsync(cancellationToken).ConfigureAwait(false);

        TimeSpan readTimeout = TimeSpan.FromSeconds(
            Math.Clamp(new SharedPreferencesStore().Load().ReadTimeoutSeconds, 10, 300));
        using var client = new AfcIPhoneClient(readTimeout);
        await client.ConnectAsync(cancellationToken).ConfigureAwait(false);

        var enumerator = new DcimEnumerator(client);
        var files = new List<RemoteFile>();
        long totalBytes = 0;
        await foreach (RemoteFile file in enumerator.EnumerateAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            files.Add(file);
            totalBytes += file.Size;
        }

        string destination = Path.GetFullPath(request.DestinationPath);
        preflight.EnsureDestinationWritable(destination);
        preflight.EnsureSufficientFreeSpace(destination, totalBytes);

        using TransferJournal journal = TransferJournal.Open(destination);
        DeviceInfo? device = client.Device;
        journal.BindDevice(device?.Udid);
        if (device is not null)
        {
            journal.UpsertDevice(device.Udid, device.Name, device.ProductType, DateTimeOffset.UtcNow);
        }

        OrganizeScheme requestedScheme = string.IsNullOrWhiteSpace(request.OrganizeScheme)
            ? OrganizeScheme.Month
            : OrganizeSchemes.Parse(request.OrganizeScheme.Trim());
        OrganizeScheme effectiveScheme = journal.GetOrganizeScheme() ?? requestedScheme;
        if (journal.GetOrganizeScheme() is null)
        {
            journal.SetOrganizeScheme(effectiveScheme);
        }

        foreach (RemoteFile file in files)
        {
            journal.EnsurePending(file);
        }

        var transferProgress = new TransferProgress(files.Count, totalBytes);
        progress.Report(transferProgress.Snapshot());

        string? effectiveSubdir = request.DeviceSubdir;
        if (string.IsNullOrWhiteSpace(effectiveSubdir) && request.GroupByDevice && device is not null)
        {
            effectiveSubdir = LibraryStorageService.SanitizeDeviceFolderName(device.Name ?? device.ProductType, "iPhone");
        }

        using var copier = new FileCopier(
            client,
            journal,
            new DateFolderOrganizer(),
            new ExifMetadataExtractor(),
            destination,
            effectiveScheme,
            readTimeout: readTimeout,
            onBytesStreamed: transferProgress.RecordBytes,
            deviceSubfolder: effectiveSubdir);
        copier.CleanStaging();

        int copied = 0;
        int skipped = 0;
        int failed = 0;

        foreach (RemoteFile file in files)
        {
            await pauseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            string fileName = Path.GetFileName(file.Path);
            transferProgress.StartFile(fileName, file.Size);
            CopyResult result = await copier.CopyAsync(file, cancellationToken).ConfigureAwait(false);
            string itemStatus;
            if (result.Status == CopyStatus.Skipped)
            {
                transferProgress.RecordSkippedBytes(file.Size);
                skipped++;
                itemStatus = "skipped";
            }
            else if (result.Status == CopyStatus.Copied)
            {
                copied++;
                itemStatus = "copied";
            }
            else
            {
                failed++;
                itemStatus = "failed";
            }

            request.OnItemCompleted?.Invoke(new TaskTransferItem(
                Status: itemStatus,
                SourcePath: file.Path,
                TargetPath: result.RelativeDestPath ?? string.Empty,
                FileName: fileName,
                SizeBytes: file.Size,
                SizeText: ByteSize.Humanize(file.Size),
                Details: result.Error));

            transferProgress.CompleteFile(result.Status);
            progress.Report(transferProgress.Snapshot());
        }

        return new IPhoneBackupExecutionResult(copied, skipped, failed, WasCancelled: false);
    }
}
