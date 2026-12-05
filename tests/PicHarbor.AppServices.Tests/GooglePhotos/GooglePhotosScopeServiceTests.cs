using Microsoft.Data.Sqlite;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Device;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Scope;
using Shouldly;
using Xunit;

namespace PicHarbor.AppServices.Tests.GooglePhotos;

public sealed class GooglePhotosScopeServiceTests : IDisposable
{
    private readonly string tempDir;
    private readonly GooglePhotosScopeService scopeService = new();

    public GooglePhotosScopeServiceTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-gp-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExtractCredentialState_parses_email_and_handles_missing_credentials()
    {
        var empty = GooglePhotosScopeService.ExtractCredentialState("", "");
        empty.IsConnected.ShouldBeFalse();
        empty.AccountLabelKey.ShouldBe("GoogleAccountNoCredential");

        var withEmail = GooglePhotosScopeService.ExtractCredentialState("Token=abc&Email=alice%40example.com&Extra=1", "");
        withEmail.IsConnected.ShouldBeTrue();
        withEmail.Email.ShouldBe("alice@example.com");
        withEmail.AccountLabelKey.ShouldBeNull();

        var opaque = GooglePhotosScopeService.ExtractCredentialState("Token=opaque-only", "");
        opaque.IsConnected.ShouldBeTrue();
        opaque.Email.ShouldBeNull();
        opaque.AccountLabelKey.ShouldBe("GoogleCredentialNoEmail");
    }

    [Fact]
    public void ResolveConnectionStatus_and_HasEffectiveCredential_respect_auth_method()
    {
        GooglePhotosScopeService.HasEffectiveCredential(GooglePhotosAuthMethod.OAuthCookie, "cookie", "").ShouldBeTrue();
        GooglePhotosScopeService.HasEffectiveCredential(GooglePhotosAuthMethod.AndroidAuthData, "cookie", "").ShouldBeFalse();
        GooglePhotosScopeService.HasEffectiveCredential(GooglePhotosAuthMethod.AndroidAuthData, "", "auth").ShouldBeTrue();

        GooglePhotosScopeService.ResolveConnectionStatus(GooglePhotosAuthMethod.OAuthCookie, true, "a@b.com", "c", "")
            .ResourceKey.ShouldBe("FmtGoogleAccountReady");
        GooglePhotosScopeService.ResolveConnectionStatus(GooglePhotosAuthMethod.OAuthCookie, false, "", "c", "")
            .ResourceKey.ShouldBe("GoogleCredentialPending");
        GooglePhotosScopeService.ResolveConnectionStatus(GooglePhotosAuthMethod.AndroidAuthData, false, "", "", "")
            .ResourceKey.ShouldBe("GoogleAuthDataMissing");
    }

    [Theory]
    [InlineData("automatic", GooglePhotosLiveStrategy.Automatic)]
    [InlineData("motion", GooglePhotosLiveStrategy.Motion)]
    [InlineData("appleReconcile", GooglePhotosLiveStrategy.AppleReconcile)]
    [InlineData("applePair", GooglePhotosLiveStrategy.ApplePair)]
    [InlineData("unknown", GooglePhotosLiveStrategy.Automatic)]
    public void LiveStrategy_round_trips_and_defaults_to_automatic(string raw, GooglePhotosLiveStrategy expected)
    {
        GooglePhotosLiveStrategy parsed = GooglePhotosScopeService.ParseLiveStrategy(raw);
        parsed.ShouldBe(expected);
        GooglePhotosScopeService.ParseLiveStrategy(GooglePhotosScopeService.FormatLiveStrategy(expected)).ShouldBe(expected);
    }

    [Fact]
    public void EstimateScope_counts_archive_photos_videos_manual_filter_and_undated_items()
    {
        SeedArchive(
            ("2026-01/IMG_001.jpg", 2000, "2026-01-15T10:00:00Z"),
            ("2026-01/VID_001.mp4", 5000, "2026-01-20T12:00:00Z"),
            ("2026-02/IMG_UNDATED.png", 3000, null));

        var allEstimate = scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.All, "", new ScopeFilterSet());
        allEstimate.TotalFiles.ShouldBe(3);
        allEstimate.PhotoCount.ShouldBe(2);
        allEstimate.VideoCount.ShouldBe(1);
        allEstimate.TotalBytes.ShouldBe(10000);
        allEstimate.UndatedCandidateCount.ShouldBe(0);

        // Date filter tracks undated entries when UndatedPolicy.Include is active.
        var datedFilter = new ScopeFilterSet
        {
            DateFrom = new DateTime(2026, 1, 1),
            DateTo = new DateTime(2026, 1, 31),
            UndatedPolicy = UndatedFilePolicy.Include,
        };
        var datedEstimate = scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.All, "", datedFilter);
        datedEstimate.TotalFiles.ShouldBe(3);
        datedEstimate.UndatedCandidateCount.ShouldBe(1);

        // Manual selection restricts to selected archive paths.
        scopeService.AddPickedFiles(tempDir, [Path.Combine(tempDir, "2026-01", "IMG_001.jpg"), Path.Combine(Path.GetTempPath(), "outside.jpg")]);
        var manualEstimate = scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.ManualSelection, "", new ScopeFilterSet());
        manualEstimate.TotalFiles.ShouldBe(1);
        manualEstimate.PhotoCount.ShouldBe(1);
        manualEstimate.VideoCount.ShouldBe(0);
    }

    [Fact]
    public void EstimateScope_handles_custom_target_file_directory_and_missing()
    {
        string externalDir = Path.Combine(tempDir, "ext");
        Directory.CreateDirectory(externalDir);
        string singleFile = Path.Combine(externalDir, "a.jpg");
        File.WriteAllBytes(singleFile, new byte[1500]);

        scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.CustomTarget, "", new ScopeFilterSet())
            .SummaryKey.ShouldBe("GoogleScopePickExternal");

        var dirEst = scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.CustomTarget, externalDir, new ScopeFilterSet());
        dirEst.SummaryKey.ShouldBe("FmtGoogleScopeDir");
        dirEst.TotalFiles.ShouldBe(1);

        var fileEst = scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.CustomTarget, singleFile, new ScopeFilterSet());
        fileEst.SummaryKey.ShouldBe("FmtGoogleScopeFile");
        fileEst.TotalBytes.ShouldBe(1500);

        scopeService.EstimateScope(tempDir, GooglePhotosScopeMode.CustomTarget, Path.Combine(tempDir, "missing"), new ScopeFilterSet())
            .SummaryKey.ShouldBe("GoogleScopeMissing");
    }

    [Fact]
    public void ManualSelection_crud_round_trips_against_archive_journal()
    {
        SeedArchive(("2026-01/IMG_001.jpg", 2048, "2026-01-10T08:30:00Z"));
        string file = Path.Combine(tempDir, "2026-01", "IMG_001.jpg");

        int added = scopeService.AddPickedFiles(tempDir, [file]);
        added.ShouldBe(1);

        IReadOnlyList<GooglePhotosManualItem> loaded = scopeService.LoadManualSelections(tempDir);
        loaded.Count.ShouldBe(1);
        loaded[0].RelativePath.ShouldBe("2026-01/IMG_001.jpg");
        loaded[0].SizeBytes.ShouldBe(2048);

        scopeService.RemoveManualItem(tempDir, "2026-01/IMG_001.jpg");
        scopeService.GetManualSelectionPaths(tempDir).ShouldBeEmpty();

        scopeService.AddPickedFiles(tempDir, [file]);
        scopeService.ClearManualSelections(tempDir);
        scopeService.GetManualSelectionPaths(tempDir).ShouldBeEmpty();
    }

    [Fact]
    public void PartitionExistingAndMissingPaths_splits_relative_and_absolute_paths()
    {
        string existingFile = Path.Combine(tempDir, "photo.jpg");
        File.WriteAllBytes(existingFile, [1, 2, 3]);

        var (existing, missing) = GooglePhotosScopeService.PartitionExistingAndMissingPaths(
            [("", "photo.jpg"), (Path.Combine(tempDir, "gone.jpg"), "gone.jpg")],
            tempDir);

        existing.ShouldBe([existingFile]);
        missing.ShouldBe([Path.Combine(tempDir, "gone.jpg")]);
    }

    private void SeedArchive(params (string DestPath, long Size, string? ExifIso)[] entries)
    {
        using var journal = TransferJournal.Open(tempDir);
        foreach (var (destPath, size, exifIso) in entries)
        {
            string full = Path.Combine(tempDir, destPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, new byte[size]);

            var rf = new RemoteFile("/DCIM/" + Path.GetFileName(destPath), size, null);
            journal.EnsurePending(rf);
            var metadata = exifIso is null
                ? MediaMetadata.Empty
                : new MediaMetadata(DateTime.Parse(exifIso), null, null, null, null);
            journal.MarkDone(rf.Path, rf.Size, destPath, metadata, DateTimeOffset.UtcNow);
        }
    }
}
