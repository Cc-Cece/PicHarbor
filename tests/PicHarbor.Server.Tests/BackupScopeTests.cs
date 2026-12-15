using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PicHarbor.Core.Device;
using PicHarbor.Server.Tasks;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class BackupScopeTests
{
    private static readonly IReadOnlyList<RemoteFile> SampleFiles =
    [
        new("/DCIM/100APPLE/IMG_0001.HEIC", 2048, new DateTimeOffset(2025, 1, 10, 12, 0, 0, TimeSpan.Zero)),
        new("/DCIM/100APPLE/IMG_0001.MOV", 4096, new DateTimeOffset(2025, 1, 10, 12, 0, 0, TimeSpan.Zero)),
        new("/DCIM/101APPLE/IMG_0002.JPG", 1024, new DateTimeOffset(2025, 6, 15, 12, 0, 0, TimeSpan.Zero)),
        new("/DCIM/101APPLE/IMG_0003.JPG", 1024, null)
    ];

    [Fact]
    public void IPhoneScopeFilter_AppliesDateFolderManualAndUndatedWithLivePairPreservation()
    {
        // All
        var all = CoreIPhoneBackupRunner.ApplyScopeFilter(SampleFiles, new IPhoneBackupExecutionRequest("C:\\tmp", null, "month", ScopeMode: "all"));
        all.Count.ShouldBe(4);

        // Date (include undated = true)
        var dateWithUndated = CoreIPhoneBackupRunner.ApplyScopeFilter(SampleFiles, new IPhoneBackupExecutionRequest(
            "C:\\tmp", null, "month",
            ScopeMode: "date",
            DateFrom: new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            DateTo: new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero),
            IncludeUndated: true));
        dateWithUndated.Select(f => f.Path).ShouldContain("/DCIM/100APPLE/IMG_0001.HEIC");
        dateWithUndated.Select(f => f.Path).ShouldContain("/DCIM/100APPLE/IMG_0001.MOV");
        dateWithUndated.Select(f => f.Path).ShouldContain("/DCIM/101APPLE/IMG_0003.JPG");
        dateWithUndated.Select(f => f.Path).ShouldNotContain("/DCIM/101APPLE/IMG_0002.JPG");

        // Date (include undated = false)
        var dateSkipUndated = CoreIPhoneBackupRunner.ApplyScopeFilter(SampleFiles, new IPhoneBackupExecutionRequest(
            "C:\\tmp", null, "month",
            ScopeMode: "date",
            DateFrom: new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            DateTo: new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero),
            IncludeUndated: false));
        dateSkipUndated.Count.ShouldBe(2);
        dateSkipUndated.Select(f => f.Path).ShouldNotContain("/DCIM/101APPLE/IMG_0003.JPG");

        // Folder
        var folder = CoreIPhoneBackupRunner.ApplyScopeFilter(SampleFiles, new IPhoneBackupExecutionRequest(
            "C:\\tmp", null, "month",
            ScopeMode: "folder",
            SelectedSubfolders: ["100APPLE"]));
        folder.Count.ShouldBe(2);
        folder.All(f => f.Path.Contains("100APPLE")).ShouldBeTrue();

        // Manual (selecting IMG_0001.HEIC preserves paired IMG_0001.MOV)
        var manual = CoreIPhoneBackupRunner.ApplyScopeFilter(SampleFiles, new IPhoneBackupExecutionRequest(
            "C:\\tmp", null, "month",
            ScopeMode: "manual",
            TargetRelativePaths: ["2025-01/IMG_0001.HEIC"]));
        manual.Count.ShouldBe(2);
        manual.Select(f => f.Path).ShouldContain("/DCIM/100APPLE/IMG_0001.MOV");
    }

    [Fact]
    public async Task WirelessScopeEndpoints_SaveLoadAndValidateScopeSpec()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        string peerId = "test-peer-" + Guid.NewGuid().ToString("N")[..8];

        // Save valid date scope
        HttpResponseMessage putResp = await client.PutAsJsonAsync($"/api/wireless/scope/{peerId}", new
        {
            mode = "date",
            dateEnabled = true,
            from = "2025-01-01",
            to = "2025-12-31",
            photos = true,
            videos = true,
            ignoreSmallImages = true,
            minImageKb = 120,
            filterCache = true
        }, ct);
        putResp.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Read back
        HttpResponseMessage getResp = await client.GetAsync($"/api/wireless/scope/{peerId}", ct);
        getResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonObject json = JsonNode.Parse(await getResp.Content.ReadAsStringAsync(ct))!.AsObject();
        json["scope"]!["mode"]!.GetValue<string>().ShouldBe("date");
        json["scope"]!["minImageKb"]!.GetValue<int>().ShouldBe(120);

        // Reject invalid scope (neither photos nor videos)
        HttpResponseMessage badResp = await client.PutAsJsonAsync($"/api/wireless/scope/{peerId}", new
        {
            mode = "all",
            photos = false,
            videos = false
        }, ct);
        badResp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
