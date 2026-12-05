using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Preflight;
using PicHarbor.Core.Progress;
using PicHarbor.Core.Scope;
using PicHarbor.Core.Storage;
using PicHarbor.Core.Transfer;
using PicHarbor.Core.Util;

namespace PicHarbor.Server.Tasks;

public sealed record IPhoneBackupExecutionRequest(
    string DestinationPath,
    string? DeviceSubdir,
    string? OrganizeScheme,
    bool GroupByDevice = false,
    string? ScopeMode = null,
    DateTimeOffset? DateFrom = null,
    DateTimeOffset? DateTo = null,
    IReadOnlyList<string>? SelectedSubfolders = null,
    IReadOnlyList<string>? TargetRelativePaths = null,
    bool IncludeUndated = true,
    Action<TaskTransferItem>? OnItemCompleted = null);

public sealed record IPhoneBackupExecutionResult(
    int CopiedCount,
    int SkippedCount,
    int FailedCount,
    bool WasCancelled,
    UsbScanDiagnostics? Diagnostics = null,
    int SuspectedOptimizedCount = 0);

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
        UsbMediaScanResult scanResult = await enumerator.EnumerateMediaRootsAsync(includeCplAssets: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        var files = scanResult.Files.ToList();

        files = ApplyScopeFilter(files, request);
        long totalBytes = files.Sum(f => f.Size);

        string destination = Path.GetFullPath(request.DestinationPath);
        preflight.EnsureDestinationWritable(destination);
        preflight.EnsureSufficientFreeSpace(destination, totalBytes);

        using TransferJournal journal = TransferJournal.Open(destination);
        DeviceInfo? device = client.Device;
        journal.BindDevice(device?.Udid);
        if (device is not null)
        {
            journal.UpsertDevice(device.Udid, device.Name, device.ProductType, DateTimeOffset.UtcNow);
            if (!string.IsNullOrWhiteSpace(device.SerialNumber))
            {
                DeviceIdentityService.TryInheritConnectedIPhone(
                    destination,
                    device.Udid,
                    device.SerialNumber,
                    device.ProductType,
                    device.Name);
            }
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

        return new IPhoneBackupExecutionResult(
            copied,
            skipped,
            failed,
            WasCancelled: false,
            Diagnostics: scanResult.Diagnostics,
            SuspectedOptimizedCount: copier.SuspectedOptimizedCount);
    }

    public static List<RemoteFile> ApplyScopeFilter(
        IReadOnlyList<RemoteFile> sourceFiles,
        IPhoneBackupExecutionRequest request)
    {
        if (sourceFiles.Count == 0)
        {
            return [];
        }

        ScopeMode mode = ParseScopeMode(request.ScopeMode);
        if (mode == ScopeMode.All)
        {
            return sourceFiles.ToList();
        }

        if (mode == ScopeMode.Manual)
        {
            if (request.TargetRelativePaths is null || request.TargetRelativePaths.Count == 0)
            {
                return [];
            }

            var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in request.TargetRelativePaths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string normalized = raw.Replace('\\', '/').Trim();
                targetNames.Add(normalized);
                string fileName = Path.GetFileName(normalized);
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    targetNames.Add(fileName);
                }
            }

            var matchedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RemoteFile f in sourceFiles)
            {
                string normPath = f.Path.Replace('\\', '/').TrimStart('/');
                string name = Path.GetFileName(normPath);
                if (targetNames.Contains(normPath) || targetNames.Contains(f.Path) || targetNames.Contains(name))
                {
                    matchedStems.Add(IPhoneBackupScopeResolver.GetMediaStemKey(f.Path));
                }
            }

            return sourceFiles
                .Where(f => matchedStems.Contains(IPhoneBackupScopeResolver.GetMediaStemKey(f.Path)))
                .ToList();
        }

        IReadOnlyList<RemoteFile> candidates = sourceFiles;
        if (mode == ScopeMode.Date && !request.IncludeUndated)
        {
            candidates = sourceFiles.Where(f => f.ModifiedAt.HasValue).ToList();
        }

        var criteria = new IPhoneBackupScopeCriteria
        {
            ScopeMode = mode,
            DateFrom = request.DateFrom?.LocalDateTime.Date,
            DateTo = request.DateTo?.LocalDateTime.Date,
            SelectedSubfolders = mode == ScopeMode.Folder && request.SelectedSubfolders is { Count: > 0 }
                ? new HashSet<string>(request.SelectedSubfolders, StringComparer.OrdinalIgnoreCase)
                : null
        };

        return IPhoneBackupScopeResolver.Filter(candidates, criteria);
    }

    internal static ScopeMode ParseScopeMode(string? raw) =>
        raw?.Trim().ToLowerInvariant() switch
        {
            "date" or "daterange" => ScopeMode.Date,
            "folder" or "subfolder" or "subfolders" => ScopeMode.Folder,
            "manual" or "manualselection" or "selected" => ScopeMode.Manual,
            _ => ScopeMode.All
        };
}
