using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class LibraryGallerySearchApiTests
{
    [Fact]
    public async Task LibrariesGallerySearchItemsAndFileDownload_WorkAgainstFixtureLibrary()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. Libraries list
        HttpResponseMessage libsResp = await client.GetAsync("/api/libraries", ct);
        libsResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await libsResp.Content.ReadAsStringAsync(ct)))
        {
            JsonElement libs = doc.RootElement.GetProperty("libraries");
            libs.GetArrayLength().ShouldBe(1);
            libs[0].GetProperty("id").GetString().ShouldBe("main");
            libs[0].GetProperty("available").GetBoolean().ShouldBeTrue();
        }

        // 2. Gallery pagination (3 seeded items, pageSize=2 -> page 1 has 2 + hasMore=true, page 2 has 1 + hasMore=false)
        HttpResponseMessage page1 = await client.GetAsync("/api/libraries/main/gallery?page=1&pageSize=2&sort=captured&desc=true", ct);
        page1.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await page1.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(3);
            doc.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
            JsonElement items = doc.RootElement.GetProperty("items");
            items.GetArrayLength().ShouldBe(2);
            items[0].GetProperty("fileName").GetString().ShouldBe("B.MOV");
            items[1].GetProperty("fileName").GetString().ShouldBe("A.JPG");
        }

        HttpResponseMessage page2 = await client.GetAsync("/api/libraries/main/gallery?page=2&pageSize=2&sort=captured&desc=true", ct);
        page2.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await page2.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
            JsonElement items = doc.RootElement.GetProperty("items");
            items.GetArrayLength().ShouldBe(1);
            items[0].GetProperty("fileName").GetString().ShouldBe("Screenshot_C.PNG");
        }

        // 3. Search with camera + GPS filter
        HttpResponseMessage searchResp = await client.GetAsync("/api/libraries/main/search?camera=iPhone&hasGps=true", ct);
        searchResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(1);
            doc.RootElement.GetProperty("items")[0].GetProperty("relativePath").GetString().ShouldBe("2024-08/A.JPG");
        }

        // 4. Item metadata
        HttpResponseMessage itemResp = await client.GetAsync("/api/libraries/main/items/2024-08/A.JPG", ct);
        itemResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (JsonDocument doc = JsonDocument.Parse(await itemResp.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("cameraModel").GetString().ShouldBe("iPhone 15 Pro");
            doc.RootElement.GetProperty("fileExists").GetBoolean().ShouldBeTrue();
        }

        // 5. Original file download
        HttpResponseMessage fileResp = await client.GetAsync("/api/libraries/main/files/2024-08/A.JPG", ct);
        fileResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        fileResp.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
        byte[] bytes = await fileResp.Content.ReadAsByteArrayAsync(ct);
        bytes.ShouldBe(ServerTestHost.SamplePhotoBytes);

        // 6. Reused Gui gallery static asset served when authenticated
        HttpResponseMessage assetResp = await client.GetAsync("/gallery-assets/gallery.js", ct);
        assetResp.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
