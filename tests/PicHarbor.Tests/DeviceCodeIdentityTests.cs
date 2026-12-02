using PicHarbor.Core.Device;
using Xunit;

namespace PicHarbor.Tests;

public sealed class DeviceCodeIdentityTests
{
    [Fact]
    public void AndroidDerivation_IsDeterministicAndNormalizesPhoneFormats()
    {
        DeviceCodeDerivation a = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13800138000");
        DeviceCodeDerivation b = DeviceCodeIdentity.DeriveAndroidCode(" m2012k11ac ", "+86 138-0013-8000");
        DeviceCodeDerivation c = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "0086 138 0013 8000");

        Assert.Equal(6, a.DeviceCode.Length);
        Assert.Equal(a.DeviceCode, b.DeviceCode);
        Assert.Equal(a.DeviceCode, c.DeviceCode);
        Assert.Equal(a.InputHash, b.InputHash);
        Assert.True(DeviceCodeIdentity.IsValidDeviceCode(a.DeviceCode));

        // Alphabet must never emit ambiguous 0, O, 1, I
        foreach (char ch in a.DeviceCode)
        {
            Assert.Contains(ch, DeviceCodeIdentity.Alphabet);
            Assert.DoesNotContain(ch, "0O1I");
        }
    }

    [Fact]
    public void AndroidDerivation_DifferentModelsProduceDifferentCodesForSamePhone()
    {
        DeviceCodeDerivation d1 = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13800138000");
        DeviceCodeDerivation d2 = DeviceCodeIdentity.DeriveAndroidCode("2201123C", "13800138000");

        Assert.NotEqual(d1.DeviceCode, d2.DeviceCode);
    }

    [Fact]
    public void IPhoneDerivation_IsDeterministicAndCaseInsensitive()
    {
        DeviceCodeDerivation a = DeviceCodeIdentity.DeriveIPhoneCode("F2LZN123ABCD");
        DeviceCodeDerivation b = DeviceCodeIdentity.DeriveIPhoneCode(" f2lzn-123-abcd ");

        Assert.Equal(6, a.DeviceCode.Length);
        Assert.Equal(a.DeviceCode, b.DeviceCode);
        Assert.True(DeviceCodeIdentity.IsValidDeviceCode(a.DeviceCode));
    }

    [Fact]
    public void IdentityFile_ParsesV2JsonAndLegacyPhCode()
    {
        DeviceCodeDerivation d = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13800138000");
        string json = DeviceCodeIdentity.SerializeIdentityFile(
            new DeviceIdentityFilePayload(2, d.DeviceCode, "android", "M2012K11AC", DateTimeOffset.UtcNow));

        ParsedIdentityFile parsedV2 = DeviceCodeIdentity.ParseIdentityFile(json);
        Assert.Equal(IdentityFileKind.DeviceCodeV2, parsedV2.Kind);
        Assert.Equal(d.DeviceCode, parsedV2.DeviceCode);

        ParsedIdentityFile parsedLegacy = DeviceCodeIdentity.ParseIdentityFile("PH-9A8B7C6D5E");
        Assert.Equal(IdentityFileKind.LegacyPhCode, parsedLegacy.Kind);
        Assert.Equal("PH-9A8B7C6D5E", parsedLegacy.LegacyPhCode);
    }

    [Fact]
    public void TemporaryBucket_PromoteAndSecondSameModelFolderNaming()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-id-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Temporary device creates persistent bucket without device code
            BoundDeviceSummary temp = DeviceIdentityService.EnsureTemporaryDevice(tempRoot, "android", "M2012K11AC");
            Assert.True(temp.IsTemporary);
            Assert.Null(temp.DeviceCode);

            // 2. Bind first device -> promotes temporary bucket & uses plain model folder
            DeviceCodeDerivation d1 = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13800138000");
            DeviceBindResult b1 = DeviceIdentityService.BindOrPromoteDevice(tempRoot, "android", "M2012K11AC", d1);
            Assert.True(b1.Ok);
            Assert.True(b1.MergedFromTemporary);
            Assert.Equal("M2012K11AC", b1.ArchiveFolder);

            // 3. Second device of same model without confirmation triggers SameModelWarning
            DeviceCodeDerivation d2 = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13900139000");
            DeviceBindResult warn = DeviceIdentityService.BindOrPromoteDevice(tempRoot, "android", "M2012K11AC", d2, confirmNewOnSameModel: false);
            Assert.False(warn.Ok);
            Assert.True(warn.SameModelWarning);

            // 4. Confirming second device uses "Model-DeviceCode" folder
            DeviceBindResult b2 = DeviceIdentityService.BindOrPromoteDevice(tempRoot, "android", "M2012K11AC", d2, confirmNewOnSameModel: true);
            Assert.True(b2.Ok);
            Assert.Equal($"M2012K11AC-{d2.DeviceCode}", b2.ArchiveFolder);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LegacyAndroid_IsInterceptedAcrossAllHints_AndMergesOnUpdateWithoutMovingArchiveFolder()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-legacy-android-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            const string legacyPh = "PH-9A8B7C6D5E";
            const string legacyUdid = "android:PH-9A8B7C6D5E";
            using (var journal = PicHarbor.Core.Journal.TransferJournal.Open(tempRoot))
            {
                journal.RegisterOrUpdateDevice(legacyUdid, "My Xiaomi", "M2012K11AC", legacyPh, "Android", DateTimeOffset.UtcNow);
            }

            // 1. Legacy Android shows NeedsIdentityUpdate = true
            IReadOnlyList<BoundDeviceSummary> before = DeviceIdentityService.ListDevices(tempRoot);
            BoundDeviceSummary legacyRow = Assert.Single(before);
            Assert.Null(legacyRow.DeviceCode);
            Assert.True(DeviceIdentityService.NeedsIdentityUpdate(legacyRow.DeviceCode, legacyRow.IsTemporary, legacyRow.Platform, legacyRow.Udid));

            // 2. Transfer interception triggers LegacyMigrationRequired via raw file, code hint, and udid hint
            DeviceVerifyResult vRaw = DeviceIdentityService.VerifyIdentity(tempRoot, "android", "M2012K11AC", legacyPh);
            Assert.Equal(DeviceVerifyState.LegacyMigrationRequired, vRaw.State);
            Assert.Equal(legacyPh, vRaw.LegacyPhCode);

            DeviceVerifyResult vHint = DeviceIdentityService.VerifyIdentity(tempRoot, "android", "M2012K11AC", null, deviceCodeHint: legacyPh);
            Assert.Equal(DeviceVerifyState.LegacyMigrationRequired, vHint.State);

            DeviceVerifyResult vUdid = DeviceIdentityService.VerifyIdentity(tempRoot, "android", "M2012K11AC", null, udidHint: legacyUdid);
            Assert.Equal(DeviceVerifyState.LegacyMigrationRequired, vUdid.State);

            // 3. Updating binds 6-char code, preserves legacy_ph_code, and does not create a duplicate row
            DeviceCodeDerivation derivation = DeviceCodeIdentity.DeriveAndroidCode("M2012K11AC", "13800138000");
            DeviceBindResult updated = DeviceIdentityService.BindOrPromoteDevice(
                tempRoot,
                "android",
                "M2012K11AC",
                derivation,
                legacyUdid: legacyUdid,
                legacyPhCode: legacyPh);

            Assert.True(updated.Ok);
            Assert.True(updated.MigratedFromLegacyPh);
            Assert.Equal(derivation.DeviceCode, updated.DeviceCode);

            IReadOnlyList<BoundDeviceSummary> after = DeviceIdentityService.ListDevices(tempRoot);
            BoundDeviceSummary boundRow = Assert.Single(after);
            Assert.Equal(derivation.DeviceCode, boundRow.DeviceCode);
            Assert.Equal(legacyPh, boundRow.LegacyPhCode);
            Assert.False(DeviceIdentityService.NeedsIdentityUpdate(boundRow.DeviceCode, boundRow.IsTemporary, boundRow.Platform, boundRow.Udid));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LegacyIPhone_PathA_InDatabaseSilentInheritance_WhenAppleSerialStored()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-iphone-pathA-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            const string udid = "00008101-000A1B2C3D4E5F60";
            const string appleSerial = "F2LZN123ABCD";
            using (var journal = PicHarbor.Core.Journal.TransferJournal.Open(tempRoot))
            {
                journal.RegisterOrUpdateDevice(udid, "Yuto iPhone", "iPhone15,2", appleSerial, "iPhone", DateTimeOffset.UtcNow);
            }

            // Path A runs automatically on ListDevices / TryInheritLegacyIPhonesInDatabase
            IReadOnlyList<BoundDeviceSummary> devices = DeviceIdentityService.ListDevices(tempRoot);
            BoundDeviceSummary row = Assert.Single(devices);
            string expectedCode = DeviceCodeIdentity.DeriveIPhoneCode(appleSerial).DeviceCode;

            Assert.Equal(expectedCode, row.DeviceCode);
            Assert.False(DeviceIdentityService.NeedsIdentityUpdate(row.DeviceCode, row.IsTemporary, row.Platform, row.Udid));
            Assert.False(DeviceIdentityService.IsPendingIPhoneAutoInherit(row.DeviceCode, row.IsTemporary, row.Platform, row.Udid));

            // Never intercepted
            DeviceVerifyResult verify = DeviceIdentityService.VerifyIdentity(tempRoot, "iphone", "iPhone15,2", null, udidHint: udid);
            Assert.Equal(DeviceVerifyState.Matched, verify.State);
            Assert.Equal(expectedCode, verify.DeviceCode);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LegacyIPhone_PathB_OnConnectUsbSilentInheritance_WhenOnlyUdidWasStored()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-iphone-pathB-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            const string udid = "00008101-000A1B2C3D4E5F60";
            const string appleSerial = "F2LZN123ABCD";
            using (var journal = PicHarbor.Core.Journal.TransferJournal.Open(tempRoot))
            {
                // Older WPF stored UDID in hardware_serial (not Apple SerialNumber)
                journal.RegisterOrUpdateDevice(udid, "Yuto iPhone", "iPhone15,2", udid, "iPhone", DateTimeOffset.UtcNow);
            }

            // Before USB connect: Path A does NOT mis-derive from UDID, never prompts/blocks, marked pending auto-inherit
            IReadOnlyList<BoundDeviceSummary> before = DeviceIdentityService.ListDevices(tempRoot);
            BoundDeviceSummary beforeRow = Assert.Single(before);
            Assert.Null(beforeRow.DeviceCode);
            Assert.False(DeviceIdentityService.NeedsIdentityUpdate(beforeRow.DeviceCode, beforeRow.IsTemporary, beforeRow.Platform, beforeRow.Udid));
            Assert.True(DeviceIdentityService.IsPendingIPhoneAutoInherit(beforeRow.DeviceCode, beforeRow.IsTemporary, beforeRow.Platform, beforeRow.Udid));

            DeviceVerifyResult verifyBefore = DeviceIdentityService.VerifyIdentity(tempRoot, "iphone", "iPhone15,2", null, udidHint: udid);
            Assert.Equal(DeviceVerifyState.Matched, verifyBefore.State);

            // On next USB connect: lockdownd reports SerialNumber -> Path B silently inherits in place
            DeviceBindResult? inherited = DeviceIdentityService.TryInheritConnectedIPhone(tempRoot, udid, appleSerial, "iPhone15,2", "Yuto iPhone");
            Assert.NotNull(inherited);
            Assert.True(inherited!.Ok);
            string expectedCode = DeviceCodeIdentity.DeriveIPhoneCode(appleSerial).DeviceCode;
            Assert.Equal(expectedCode, inherited.DeviceCode);

            IReadOnlyList<BoundDeviceSummary> after = DeviceIdentityService.ListDevices(tempRoot);
            BoundDeviceSummary afterRow = Assert.Single(after);
            Assert.Equal(expectedCode, afterRow.DeviceCode);
            Assert.False(DeviceIdentityService.IsPendingIPhoneAutoInherit(afterRow.DeviceCode, afterRow.IsTemporary, afterRow.Platform, afterRow.Udid));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
