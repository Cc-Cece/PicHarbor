using PicHarbor.AppServices.Abstractions;
using PicHarbor.Core.Android;
using PicHarbor.Core.Device;

namespace PicHarbor.AppServices.AndroidBackup;

/// <summary>
/// Coordinates reading, generating, pairing, and migrating Android device identities across FTP and the archive DB.
/// </summary>
public sealed class AndroidDeviceIdentityCoordinator
{
    private static readonly TimeSpan IdentityReadTimeout = TimeSpan.FromSeconds(8);

    private readonly IAndroidFtpSessionFactory sessionFactory;
    private readonly IArchiveDeviceRepository repository;
    private readonly IAndroidBackupDialogService dialogService;
    private readonly Func<string> serialGenerator;

    /// <summary>Creates a new <see cref="AndroidDeviceIdentityCoordinator"/>.</summary>
    public AndroidDeviceIdentityCoordinator(
        IAndroidFtpSessionFactory sessionFactory,
        IArchiveDeviceRepository repository,
        IAndroidBackupDialogService dialogService,
        Func<string>? serialGenerator = null)
    {
        this.sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        this.repository = repository ?? throw new ArgumentNullException(nameof(repository));
        this.dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        this.serialGenerator = serialGenerator ?? DeviceSerialGenerator.CreateInternalId;
    }

    /// <summary>Reads the remote identity file from the phone over FTP and compares it with the local baseline.</summary>
    public async Task<AndroidIdentityReadResult> ReadDeviceIdentityAsync(
        AndroidFtpEndpoint endpoint,
        string currentDeviceId,
        string destinationPath,
        bool silent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (string.IsNullOrWhiteSpace(endpoint.Host))
        {
            return new AndroidIdentityReadResult(
                Executed: false,
                AdoptedNewId: false,
                AdoptedDeviceId: null,
                ResolvedDisplayName: null,
                Status: null);
        }

        try
        {
            using IAndroidFtpSession ftp = sessionFactory.CreateSession();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(IdentityReadTimeout);

            await ftp.ConnectAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
            DeviceIdentityResult identity = await ftp
                .ResolveIdentityAsync(AndroidRemoteLayout.RootDirectory, currentDeviceId, timeoutCts.Token)
                .ConfigureAwait(false);

            string remoteId = identity.RemoteId ?? string.Empty;
            switch (identity.Match)
            {
                case DeviceIdentityMatch.Matched:
                    {
                        string? storedName = await TryLookupDisplayNameAsync(destinationPath, remoteId).ConfigureAwait(false);
                        return new AndroidIdentityReadResult(
                            Executed: true,
                            AdoptedNewId: false,
                            AdoptedDeviceId: null,
                            ResolvedDisplayName: storedName,
                            Status: new AndroidIdentityStatus("FmtAndroidIdReadOk", "已读取手机端标识：{0}", IsWarning: false, remoteId));
                    }

                case DeviceIdentityMatch.NoBaseline when !string.IsNullOrWhiteSpace(remoteId):
                    {
                        string? storedName = await TryLookupDisplayNameAsync(destinationPath, remoteId).ConfigureAwait(false);
                        return new AndroidIdentityReadResult(
                            Executed: true,
                            AdoptedNewId: true,
                            AdoptedDeviceId: remoteId,
                            ResolvedDisplayName: storedName,
                            Status: new AndroidIdentityStatus("FmtAndroidIdReadAdopted", "已读取并采用手机端标识：{0}", IsWarning: false, remoteId));
                    }

                case DeviceIdentityMatch.Mismatched:
                    return new AndroidIdentityReadResult(
                        Executed: true,
                        AdoptedNewId: false,
                        AdoptedDeviceId: null,
                        ResolvedDisplayName: null,
                        Status: new AndroidIdentityStatus(
                            "FmtAndroidIdReadMismatch",
                            "手机端标识 {0} 与本机记录 {1} 不一致，请确认是否连错了设备。",
                            IsWarning: true,
                            remoteId,
                            currentDeviceId));

                default:
                    return new AndroidIdentityReadResult(
                        Executed: true,
                        AdoptedNewId: false,
                        AdoptedDeviceId: null,
                        ResolvedDisplayName: null,
                        Status: new AndroidIdentityStatus("AndroidIdReadMissing", "手机端没有识别文件，需要先配对。", IsWarning: true));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new AndroidIdentityReadResult(
                Executed: true,
                AdoptedNewId: false,
                AdoptedDeviceId: null,
                ResolvedDisplayName: null,
                Status: silent
                    ? null
                    : new AndroidIdentityStatus("FmtAndroidIdReadFailed", "读取手机端标识失败：{0}", IsWarning: true, ex.Message));
        }
    }

    /// <summary>
    /// Generates (or reuses a single bound wireless code) and pairs a device identifier to the Android phone,
    /// migrating archive history if the UDID changed.
    /// </summary>
    public async Task<AndroidBindIdentityResult> GenerateAndBindDeviceIdAsync(
        AndroidBindIdentityRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string current = (request.CurrentDeviceId ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(current))
        {
            (string? knownName, int sessions) = await TryLookupKnownDeviceAsync(request.DestinationPath, current)
                .ConfigureAwait(false);
            bool confirmed = await dialogService
                .ConfirmReplaceDeviceIdentityAsync(current, knownName, sessions, cancellationToken)
                .ConfigureAwait(false);
            if (!confirmed)
            {
                return new AndroidBindIdentityResult(
                    Succeeded: false,
                    CancelledByUser: true,
                    AssignedSerial: null,
                    ResolvedDisplayName: null,
                    MigratedHistory: false,
                    InfoLogMessage: null,
                    Status: null);
            }
        }

        IReadOnlyList<string> bound = string.IsNullOrWhiteSpace(current)
            ? request.BoundWirelessCodes
            : [];
        string generated = bound.Count == 1 ? bound[0] : serialGenerator();

        bool paired = await dialogService
            .RunPairingAsync(new AndroidPairingRequest(request.DeviceName, generated, request.Endpoint), cancellationToken)
            .ConfigureAwait(false);
        if (!paired)
        {
            return new AndroidBindIdentityResult(
                Succeeded: false,
                CancelledByUser: false,
                AssignedSerial: null,
                ResolvedDisplayName: null,
                MigratedHistory: false,
                InfoLogMessage: null,
                Status: new AndroidIdentityStatus("AndroidIdPairNotCompleted", "配对未完成，设备标识未改动。", IsWarning: true));
        }

        string oldUid = AndroidBackupScopePlanner.BuildDeviceUid(request.CurrentDeviceId, request.Endpoint.Host);
        string newUid = $"android:{generated}";
        string displayOld = string.IsNullOrWhiteSpace(request.CurrentDeviceId) ? request.Endpoint.Host : request.CurrentDeviceId;

        bool migrated = false;
        if (!string.IsNullOrWhiteSpace(request.DestinationPath) && Directory.Exists(request.DestinationPath))
        {
            try
            {
                if (!string.Equals(oldUid, newUid, StringComparison.OrdinalIgnoreCase))
                {
                    migrated = await repository
                        .MigrateDeviceUdidAsync(request.DestinationPath, oldUid, newUid)
                        .ConfigureAwait(false);
                }

                await repository
                    .UpdateDeviceHardwareSerialAsync(request.DestinationPath, newUid, generated)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Archive DB write failure does not invalidate pairing.
            }
        }

        string? storedName = await TryLookupDisplayNameAsync(request.DestinationPath, generated).ConfigureAwait(false);
        string log = $"[INFO] Android 设备标识已设为 {generated}（原：{displayOld}）{(migrated ? "，既有备份历史已迁移至新标识" : string.Empty)}";

        return new AndroidBindIdentityResult(
            Succeeded: true,
            CancelledByUser: false,
            AssignedSerial: generated,
            ResolvedDisplayName: storedName,
            MigratedHistory: migrated,
            InfoLogMessage: log,
            Status: new AndroidIdentityStatus("FmtAndroidIdSuccess", "已绑定设备标识：{0}", IsWarning: false, generated));
    }

    private async Task<string?> TryLookupDisplayNameAsync(string destinationPath, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) ||
            string.IsNullOrWhiteSpace(destinationPath) ||
            !Directory.Exists(destinationPath))
        {
            return null;
        }

        try
        {
            string? storedName = await repository
                .GetDeviceNameAsync(destinationPath, $"android:{deviceId}")
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(storedName) ? null : storedName;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(string? KnownName, int Sessions)> TryLookupKnownDeviceAsync(string destinationPath, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(destinationPath) || !Directory.Exists(destinationPath))
        {
            return (null, 0);
        }

        try
        {
            string uid = $"android:{deviceId}";
            string? knownName = await repository.GetDeviceNameAsync(destinationPath, uid).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(knownName))
            {
                return (null, 0);
            }

            var summary = await repository.GetDeviceBackupSummaryAsync(destinationPath, uid).ConfigureAwait(false);
            return (knownName, summary.TotalSessions);
        }
        catch
        {
            return (null, 0);
        }
    }
}
