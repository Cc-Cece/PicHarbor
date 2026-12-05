using System.Buffers.Binary;
using System.Text;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Storage;
using Xunit;

namespace PicHarbor.Tests;

public sealed class GooglePhotosLivePlannerTests : IDisposable
{
    private readonly string tempDir;

    public GooglePhotosLivePlannerTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "picharbor-live-plan-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
        catch
        {
        }
    }

    private GooglePhotosPreparedFile WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(tempDir, name);
        File.WriteAllBytes(path, bytes);
        var info = new FileInfo(path);
        return new GooglePhotosPreparedFile(path, info.Length, info.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerMillisecond, null);
    }

    private static byte[] MakeMinimalJpeg(string? appleContentId = null)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]); // SOI
        if (!string.IsNullOrEmpty(appleContentId))
        {
            byte[] marker = Encoding.ASCII.GetBytes($"AppleContentIdentifier:{appleContentId}\0");
            ms.Write([0xFF, 0xE1]);
            Span<byte> len = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(len, (ushort)(marker.Length + 2));
            ms.Write(len);
            ms.Write(marker);
        }
        ms.Write([0xFF, 0xD9]); // EOI
        return ms.ToArray();
    }

    private static byte[] MakeMinimalHeic(string? appleContentId = null)
    {
        using var ms = new MemoryStream();
        // Minimal 'ftyp' box for HEIC
        byte[] ftyp = [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c', 0, 0, 0, 0, (byte)'m', (byte)'i', (byte)'f', (byte)'1', (byte)'h', (byte)'e', (byte)'i', (byte)'c'];
        ms.Write(ftyp);
        if (!string.IsNullOrEmpty(appleContentId))
        {
            ms.Write(Encoding.ASCII.GetBytes($"AppleContentIdentifier:{appleContentId}\0"));
        }
        return ms.ToArray();
    }

    private static byte[] MakeMinimalMov(string? qtContentId = null)
    {
        using var ms = new MemoryStream();
        byte[] ftyp = [0x00, 0x00, 0x00, 0x14, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'q', (byte)'t', (byte)' ', (byte)' ', 0, 0, 0, 0, (byte)'q', (byte)'t', (byte)' ', (byte)' '];
        ms.Write(ftyp);
        if (!string.IsNullOrEmpty(qtContentId))
        {
            // Synthetic QuickTime key + 'data' atom matching real Apple MOV structure
            ms.Write(Encoding.ASCII.GetBytes("com.apple.quicktime.content.identifier"));
            byte[] valBytes = Encoding.UTF8.GetBytes(qtContentId);
            uint atomSize = (uint)(16 + valBytes.Length);
            Span<byte> hdr = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(hdr, atomSize);
            hdr[4] = (byte)'d'; hdr[5] = (byte)'a'; hdr[6] = (byte)'t'; hdr[7] = (byte)'a';
            BinaryPrimitives.WriteUInt32BigEndian(hdr.Slice(8, 4), 1); // UTF-8 type
            BinaryPrimitives.WriteUInt32BigEndian(hdr.Slice(12, 4), 0); // locale
            ms.Write(hdr);
            ms.Write(valBytes);
        }
        return ms.ToArray();
    }

    [Fact]
    public void PlanAutomatic_MatchingIdentifiers_PairsHeicAndJpegWithMov()
    {
        var heic = WriteFile("IMG_1001.HEIC", MakeMinimalHeic("APPLE-UUID-1001"));
        var mov1 = WriteFile("IMG_1001.MOV", MakeMinimalMov("APPLE-UUID-1001"));
        var jpg = WriteFile("IMG_1002.JPG", MakeMinimalJpeg("APPLE-UUID-1002"));
        var mov2 = WriteFile("IMG_1002.MOV", MakeMinimalMov("APPLE-UUID-1002"));

        LivePhotoPlanResult plan = LivePhotoPlanner.PlanAutomatic([heic, mov1, jpg, mov2]);

        Assert.Empty(plan.Warnings);
        Assert.Equal(2, plan.ApplePairs.Count);
        Assert.Empty(plan.DirectUploadFiles);
        Assert.All(plan.ApplePairs, p =>
        {
            Assert.Equal(LivePlanKind.ApplePair, p.Kind);
            Assert.Equal(2, p.Fingerprints.Count);
            Assert.True(p.SourcesUnchanged());
        });
    }

    [Fact]
    public void PlanAutomatic_AllFourWarningCodes_DegradeConservatively()
    {
        // 1. LIVE_PAIR_INCOMPLETE: mismatched Apple Content Identifiers
        var incImg = WriteFile("INC_01.HEIC", MakeMinimalHeic("ID-AAA-1111"));
        var incMov = WriteFile("INC_01.MOV", MakeMinimalMov("ID-BBB-2222"));

        // 2. LIVE_PAIR_AMBIGUOUS: 2 images + 1 video under same stem
        var ambHeic = WriteFile("AMB_01.HEIC", MakeMinimalHeic("ID-AMB-1111"));
        var ambJpg = WriteFile("AMB_01.JPG", MakeMinimalJpeg("ID-AMB-1111"));
        var ambMov = WriteFile("AMB_01.MOV", MakeMinimalMov("ID-AMB-1111"));

        // 3. MOTION_STRUCTURE_UNKNOWN: JPEG with MotionPhoto marker but truncated/corrupt payload
        byte[] corruptMotion = [0xFF, 0xD8, .. Encoding.ASCII.GetBytes("Camera:MotionPhoto=\"1\" Semantic=\"MotionPhoto\" Item:Length=\"999999\""), 0xFF, 0xD9];
        var badMotion = WriteFile("MOT_BAD.JPG", corruptMotion);

        // 4. LIVE_MIXED_REPRESENTATIONS: valid embedded Motion Photo + standalone MOV in same stem
        var seedStill = WriteFile("SEED_MIX.JPG", MakeMinimalJpeg());
        var seedVid = WriteFile("SEED_MIX.MOV", MakeMinimalMov());
        string muxedPath = MotionPhotoMux.Package(seedStill.Path, seedVid.Path, tempDir);
        string mixedJpgPath = Path.Combine(tempDir, "MIX_01.JPG");
        File.Move(muxedPath, mixedJpgPath);
        var mixedInfo = new FileInfo(mixedJpgPath);
        var mixedJpg = new GooglePhotosPreparedFile(mixedJpgPath, mixedInfo.Length, 0, null);
        var mixedMov = WriteFile("MIX_01.MOV", MakeMinimalMov("ID-MIX-1111"));

        LivePhotoPlanResult plan = LivePhotoPlanner.PlanAutomatic(
            [incImg, incMov, ambHeic, ambJpg, ambMov, badMotion, mixedJpg, mixedMov]);

        Assert.Empty(plan.ApplePairs);
        Assert.Contains(plan.Warnings, w => w.Code == LivePlanWarningCodes.PairIncomplete);
        Assert.Contains(plan.Warnings, w => w.Code == LivePlanWarningCodes.PairAmbiguous);
        Assert.Contains(plan.Warnings, w => w.Code == LivePlanWarningCodes.MotionStructureUnknown);
        Assert.Contains(plan.Warnings, w => w.Code == LivePlanWarningCodes.MixedRepresentations);

        // Confirmed motion photo in MIX_01 still uploads as MotionPhoto; corrupt motion photo degrades to Raw.
        Assert.Contains(plan.Entries, e => e.Primary.Path == mixedJpg.Path && e.Kind == LivePlanKind.MotionPhoto);
        Assert.Contains(plan.Entries, e => e.Primary.Path == badMotion.Path && e.Kind == LivePlanKind.Raw);
    }

    [Fact]
    public void PlanAutomatic_ConfirmedMotionPhoto_UploadsDirectlyWithoutRemuxing()
    {
        var seedStill = WriteFile("RAW_STILL.JPG", MakeMinimalJpeg());
        var seedVid = WriteFile("RAW_VID.MOV", MakeMinimalMov());
        string muxedPath = MotionPhotoMux.Package(seedStill.Path, seedVid.Path, tempDir);
        var muxInfo = new FileInfo(muxedPath);
        var motionFile = new GooglePhotosPreparedFile(muxedPath, muxInfo.Length, 0, null);

        LivePhotoPlanResult plan = LivePhotoPlanner.PlanAutomatic([motionFile]);

        Assert.Empty(plan.Warnings);
        Assert.Empty(plan.ApplePairs);
        LivePlanEntry entry = Assert.Single(plan.Entries);
        Assert.Equal(LivePlanKind.MotionPhoto, entry.Kind);
        Assert.Equal(muxedPath, entry.Primary.Path);
    }

    [Fact]
    public void RouteFreezeAndPlanBinding_RetryNeverSwitchesRoute_AndSourceChangeTriggersReplan()
    {
        var imgA = WriteFile("PAIR_A.HEIC", MakeMinimalHeic("UUID-PAIR-A"));
        var movA = WriteFile("PAIR_A.MOV", MakeMinimalMov("UUID-PAIR-A"));
        var imgB = WriteFile("PAIR_B.HEIC", MakeMinimalHeic("UUID-PAIR-B"));
        var movB = WriteFile("PAIR_B.MOV", MakeMinimalMov("UUID-PAIR-B"));

        LivePhotoPlanResult plan1 = LivePhotoPlanner.PlanAutomatic([imgA, movA, imgB, movB]);
        LivePhotoPlanResult reused = LivePhotoPlanner.ReuseOrReplan(plan1, [imgA, movA, imgB, movB]);
        Assert.Same(plan1, reused);

        var freezeStore = new LivePairRouteFreezeStore();
        LivePlanEntry pairA = plan1.ApplePairs.Single(p => p.Primary.Path == imgA.Path);
        LivePlanEntry pairB = plan1.ApplePairs.Single(p => p.Primary.Path == imgB.Path);

        // Pair A: still absent in cloud -> frozen to "joint"; retry stays "joint" even if cloud state flips
        Assert.Equal("joint", freezeStore.GetOrFreezeRoute(pairA, stillExistsInCloud: () => false));
        Assert.Equal("joint", freezeStore.GetOrFreezeRoute(pairA, stillExistsInCloud: () => true));

        // Pair B: still already in cloud -> frozen to "reconcile"; retry stays "reconcile" even if probe flips
        Assert.Equal("reconcile", freezeStore.GetOrFreezeRoute(pairB, stillExistsInCloud: () => true));
        Assert.Equal("reconcile", freezeStore.GetOrFreezeRoute(pairB, stillExistsInCloud: () => false));

        // Modify source file -> frozen plan detects fingerprint change and re-plans
        File.WriteAllBytes(imgA.Path, MakeMinimalHeic("UUID-DIFFERENT"));
        Assert.False(plan1.AllSourcesUnchanged());
        LivePhotoPlanResult replanned = LivePhotoPlanner.ReuseOrReplan(plan1, [imgA, movA, imgB, movB]);
        Assert.NotSame(plan1, replanned);
        Assert.Single(replanned.ApplePairs); // Only Pair B remains paired; Pair A degraded with LIVE_PAIR_INCOMPLETE
        Assert.Contains(replanned.Warnings, w => w.Code == LivePlanWarningCodes.PairIncomplete);
    }

    [Fact]
    public void SharedPreferencesStore_FreshInstallDefaultsToAutomatic_AndPreservesExistingManualStrategy()
    {
        string freshPath = Path.Combine(tempDir, "fresh-prefs.json");
        var freshStore = new SharedPreferencesStore(filePath: freshPath, legacyWpfConfigPath: "", legacyServerSettingsPath: "");
        Assert.Equal("automatic", freshStore.Load().GooglePhotosLiveStrategy);

        string existingPath = Path.Combine(tempDir, "existing-prefs.json");
        File.WriteAllText(existingPath, """{"googlePhotosLiveStrategy":"applePair"}""");
        var existingStore = new SharedPreferencesStore(filePath: existingPath, legacyWpfConfigPath: "", legacyServerSettingsPath: "");
        Assert.Equal("applePair", existingStore.Load().GooglePhotosLiveStrategy);

        string motionPath = Path.Combine(tempDir, "motion-prefs.json");
        File.WriteAllText(motionPath, """{"googlePhotosLiveStrategy":"motion"}""");
        var motionStore = new SharedPreferencesStore(filePath: motionPath, legacyWpfConfigPath: "", legacyServerSettingsPath: "");
        Assert.Equal("motion", motionStore.Load().GooglePhotosLiveStrategy);
    }
}
