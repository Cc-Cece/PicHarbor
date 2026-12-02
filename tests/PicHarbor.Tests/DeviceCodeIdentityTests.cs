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
}
