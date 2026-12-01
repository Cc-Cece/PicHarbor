using NSubstitute;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.AndroidBackup;

public sealed class AndroidArchiveFolderResolverTests : IDisposable
{
    private readonly string tempDir;
    private readonly IArchiveDeviceRepository repository = Substitute.For<IArchiveDeviceRepository>();
    private readonly IAndroidBackupDialogService dialogs = Substitute.For<IAndroidBackupDialogService>();
    private readonly AndroidArchiveFolderResolver resolver;

    public AndroidArchiveFolderResolverTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-appservices-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        resolver = new AndroidArchiveFolderResolver(repository, dialogs, FallbackStringLocalizer.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Already_locked_returns_immediately_without_db_or_dialog()
    {
        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-1", "Pixel8", "Pixel 8", isAlreadyLocked: true, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeTrue();
        result.FolderName.ShouldBe("Pixel8");
        result.WasNewlyPrompted.ShouldBeFalse();
        await repository.DidNotReceiveWithAnyArgs().GetDeviceArchiveFolderAsync(default!, default!);
        await dialogs.DidNotReceiveWithAnyArgs().PromptArchiveFolderAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Tier1_stored_archive_folder_is_adopted_without_prompt()
    {
        repository.GetDeviceArchiveFolderAsync(tempDir, "android:PH-1").Returns("Pixel_Existing");

        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-1", string.Empty, "Pixel 8", isAlreadyLocked: false, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeTrue();
        result.FolderName.ShouldBe("Pixel_Existing");
        result.WasNewlyPrompted.ShouldBeFalse();
        await dialogs.DidNotReceiveWithAnyArgs().PromptArchiveFolderAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Tier2_legacy_device_name_directory_is_adopted_and_backfilled()
    {
        Directory.CreateDirectory(Path.Combine(tempDir, "Pixel 8"));
        repository.GetDeviceArchiveFolderAsync(tempDir, "android:PH-2").Returns((string?)null);
        repository.GetDeviceNameAsync(tempDir, "android:PH-2").Returns("Pixel 8");

        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-2", string.Empty, "Pixel 8", isAlreadyLocked: false, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeTrue();
        result.FolderName.ShouldBe("Pixel 8");
        await repository.Received(1).SetDeviceArchiveFolderAsync(tempDir, "android:PH-2", "Pixel 8");
        await dialogs.DidNotReceiveWithAnyArgs().PromptArchiveFolderAsync(default!, default!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Tier3_inferred_history_directory_is_adopted_and_backfilled()
    {
        Directory.CreateDirectory(Path.Combine(tempDir, "OldPhoneFolder"));
        repository.GetDeviceArchiveFolderAsync(tempDir, "android:PH-3").Returns((string?)null);
        repository.GetDeviceNameAsync(tempDir, "android:PH-3").Returns("Renamed Phone");
        repository.InferDeviceArchiveFolderFromHistoryAsync(tempDir, "android:PH-3").Returns("OldPhoneFolder");

        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-3", string.Empty, "Renamed Phone", isAlreadyLocked: false, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeTrue();
        result.FolderName.ShouldBe("OldPhoneFolder");
        await repository.Received(1).SetDeviceArchiveFolderAsync(tempDir, "android:PH-3", "OldPhoneFolder");
    }

    [Fact]
    public async Task New_device_prompts_user_sanitizes_and_persists_folder()
    {
        repository.GetDeviceArchiveFolderAsync(tempDir, "android:PH-NEW").Returns((string?)null);
        repository.GetDeviceNameAsync(tempDir, "android:PH-NEW").Returns((string?)null);
        repository.InferDeviceArchiveFolderFromHistoryAsync(tempDir, "android:PH-NEW").Returns((string?)null);
        dialogs.PromptArchiveFolderAsync("Pixel 9", Arg.Any<Func<string, Task<string?>>>(), Arg.Any<CancellationToken>())
            .Returns("Pixel:9 Pro");

        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-NEW", string.Empty, "Pixel 9", isAlreadyLocked: false, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeTrue();
        result.WasNewlyPrompted.ShouldBeTrue();
        result.FolderName.ShouldBe("Pixel_9 Pro");
        await repository.Received(1).SetDeviceArchiveFolderAsync(tempDir, "android:PH-NEW", "Pixel_9 Pro");
    }

    [Fact]
    public async Task Cancelled_prompt_returns_unconfirmed()
    {
        dialogs.PromptArchiveFolderAsync(Arg.Any<string>(), Arg.Any<Func<string, Task<string?>>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        AndroidArchiveFolderResolution result = await resolver.EnsureArchiveFolderAsync(
            tempDir, "android:PH-CANCEL", string.Empty, "Pixel 9", isAlreadyLocked: false, TestContext.Current.CancellationToken);

        result.Confirmed.ShouldBeFalse();
        await repository.DidNotReceiveWithAnyArgs().SetDeviceArchiveFolderAsync(default!, default!, default!);
    }

    [Fact]
    public async Task ValidateArchiveFolderName_rejects_name_taken_by_other_device()
    {
        repository.IsDeviceArchiveFolderTakenByOtherAsync(tempDir, "Pixel 8", "android:PH-A").Returns(true);
        repository.IsDeviceArchiveFolderTakenByOtherAsync(tempDir, "Pixel 9", "android:PH-A").Returns(false);

        string? error = await resolver.ValidateArchiveFolderNameAsync(tempDir, "Pixel 8", "android:PH-A");
        error.ShouldNotBeNullOrWhiteSpace();
        error.ShouldContain("Pixel 8");

        string? ok = await resolver.ValidateArchiveFolderNameAsync(tempDir, "Pixel 9", "android:PH-A");
        ok.ShouldBeNull();
    }
}
