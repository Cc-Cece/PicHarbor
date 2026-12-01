using NSubstitute;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.Core.Android;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.AndroidBackup;

public sealed class AndroidDeviceIdentityCoordinatorTests : IDisposable
{
    private readonly string tempDir;
    private readonly IAndroidFtpSessionFactory sessionFactory = Substitute.For<IAndroidFtpSessionFactory>();
    private readonly IAndroidFtpSession session = Substitute.For<IAndroidFtpSession>();
    private readonly IArchiveDeviceRepository repository = Substitute.For<IArchiveDeviceRepository>();
    private readonly IAndroidBackupDialogService dialogs = Substitute.For<IAndroidBackupDialogService>();
    private readonly AndroidFtpEndpoint endpoint = new("192.168.1.50", 2121, "anonymous", "");

    public AndroidDeviceIdentityCoordinatorTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-appservices-id-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        sessionFactory.CreateSession().Returns(session);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ReadDeviceIdentity_adopts_remote_id_when_local_baseline_missing()
    {
        session.ResolveIdentityAsync(AndroidRemoteLayout.RootDirectory, "", Arg.Any<CancellationToken>())
            .Returns(new DeviceIdentityResult("PH-REMOTE1", DeviceIdentitySource.PhoneSerialFile, "PH-REMOTE1", DeviceIdentityMatch.NoBaseline));
        repository.GetDeviceNameAsync(tempDir, "android:PH-REMOTE1").Returns("My Pixel 8");

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs);
        AndroidIdentityReadResult result = await coordinator.ReadDeviceIdentityAsync(
            endpoint, string.Empty, tempDir, silent: false, TestContext.Current.CancellationToken);

        result.Executed.ShouldBeTrue();
        result.AdoptedNewId.ShouldBeTrue();
        result.AdoptedDeviceId.ShouldBe("PH-REMOTE1");
        result.ResolvedDisplayName.ShouldBe("My Pixel 8");
        result.Status.ShouldNotBeNull();
        result.Status!.ResourceKey.ShouldBe("FmtAndroidIdReadAdopted");
        result.Status.IsWarning.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadDeviceIdentity_reports_mismatch_warning()
    {
        session.ResolveIdentityAsync(AndroidRemoteLayout.RootDirectory, "PH-LOCAL", Arg.Any<CancellationToken>())
            .Returns(new DeviceIdentityResult("PH-LOCAL", DeviceIdentitySource.PcConfirmed, "PH-OTHER", DeviceIdentityMatch.Mismatched, "PH-LOCAL"));

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs);
        AndroidIdentityReadResult result = await coordinator.ReadDeviceIdentityAsync(
            endpoint, "PH-LOCAL", tempDir, silent: false, TestContext.Current.CancellationToken);

        result.AdoptedNewId.ShouldBeFalse();
        result.Status.ShouldNotBeNull();
        result.Status!.ResourceKey.ShouldBe("FmtAndroidIdReadMismatch");
        result.Status.IsWarning.ShouldBeTrue();
    }

    [Fact]
    public async Task ReadDeviceIdentity_suppresses_error_status_when_silent()
    {
        session.ConnectAsync(endpoint, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException(new IOException("Connection refused")));

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs);
        AndroidIdentityReadResult silent = await coordinator.ReadDeviceIdentityAsync(
            endpoint, "", tempDir, silent: true, TestContext.Current.CancellationToken);
        silent.Status.ShouldBeNull();

        AndroidIdentityReadResult loud = await coordinator.ReadDeviceIdentityAsync(
            endpoint, "", tempDir, silent: false, TestContext.Current.CancellationToken);
        loud.Status.ShouldNotBeNull();
        loud.Status!.ResourceKey.ShouldBe("FmtAndroidIdReadFailed");
        loud.Status.IsWarning.ShouldBeTrue();
    }

    [Fact]
    public async Task GenerateAndBind_reuses_single_bound_wireless_code_when_current_id_empty()
    {
        dialogs.RunPairingAsync(Arg.Is<AndroidPairingRequest>(r => r.TargetDeviceId == "PH-WIRELESS1"), Arg.Any<CancellationToken>())
            .Returns(true);
        repository.MigrateDeviceUdidAsync(tempDir, "android:192.168.1.50", "android:PH-WIRELESS1").Returns(true);

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs, () => "PH-MINTED");
        AndroidBindIdentityResult result = await coordinator.GenerateAndBindDeviceIdAsync(
            new AndroidBindIdentityRequest(endpoint, "Pixel 8", string.Empty, tempDir, ["PH-WIRELESS1"]),
            TestContext.Current.CancellationToken);

        result.Succeeded.ShouldBeTrue();
        result.AssignedSerial.ShouldBe("PH-WIRELESS1");
        result.MigratedHistory.ShouldBeTrue();
        await repository.Received(1).UpdateDeviceHardwareSerialAsync(tempDir, "android:PH-WIRELESS1", "PH-WIRELESS1");
    }

    [Fact]
    public async Task GenerateAndBind_asks_confirmation_before_replacing_existing_id_and_aborts_on_decline()
    {
        repository.GetDeviceNameAsync(tempDir, "android:PH-OLD").Returns("Pixel 7");
        repository.GetDeviceBackupSummaryAsync(tempDir, "android:PH-OLD").Returns((3, 120, 500_000L));
        dialogs.ConfirmReplaceDeviceIdentityAsync("PH-OLD", "Pixel 7", 3, Arg.Any<CancellationToken>()).Returns(false);

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs, () => "PH-NEW");
        AndroidBindIdentityResult result = await coordinator.GenerateAndBindDeviceIdAsync(
            new AndroidBindIdentityRequest(endpoint, "Pixel 7", "PH-OLD", tempDir, []),
            TestContext.Current.CancellationToken);

        result.Succeeded.ShouldBeFalse();
        result.CancelledByUser.ShouldBeTrue();
        await dialogs.DidNotReceiveWithAnyArgs().RunPairingAsync(default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenerateAndBind_reports_warning_when_pairing_fails()
    {
        dialogs.RunPairingAsync(Arg.Any<AndroidPairingRequest>(), Arg.Any<CancellationToken>()).Returns(false);

        var coordinator = new AndroidDeviceIdentityCoordinator(sessionFactory, repository, dialogs, () => "PH-NEW");
        AndroidBindIdentityResult result = await coordinator.GenerateAndBindDeviceIdAsync(
            new AndroidBindIdentityRequest(endpoint, "Pixel 8", string.Empty, tempDir, []),
            TestContext.Current.CancellationToken);

        result.Succeeded.ShouldBeFalse();
        result.Status.ShouldNotBeNull();
        result.Status!.ResourceKey.ShouldBe("AndroidIdPairNotCompleted");
        result.Status.IsWarning.ShouldBeTrue();
    }
}
