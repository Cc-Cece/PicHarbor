using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class VideoStreamingAndCachingTests
{
    [Fact]
    public async Task StreamEndpoint_SupportsFullRangeSuffixInvalidAndAuthGuards()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        // Unauthenticated -> 401
        HttpResponseMessage unauth = await client.GetAsync("/api/libraries/main/stream/2024-09/B.MOV", ct);
        unauth.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Full GET -> 200 with Accept-Ranges: bytes and video/quicktime
        HttpResponseMessage full = await client.GetAsync("/api/libraries/main/stream/2024-09/B.MOV", ct);
        full.StatusCode.ShouldBe(HttpStatusCode.OK);
        full.Content.Headers.ContentType!.MediaType.ShouldBe("video/quicktime");
        full.Headers.AcceptRanges.ShouldContain("bytes");
        (await full.Content.ReadAsByteArrayAsync(ct)).ShouldBe(ServerTestHost.SampleVideoBytes);

        // Explicit byte range -> 206 with exact slice
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/libraries/main/stream/2024-09/B.MOV"))
        {
            req.Headers.Range = new RangeHeaderValue(100, 199);
            HttpResponseMessage partial = await client.SendAsync(req, ct);
            partial.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
            partial.Content.Headers.ContentRange!.From.ShouldBe(100);
            partial.Content.Headers.ContentRange.To.ShouldBe(199);
            partial.Content.Headers.ContentRange.Length.ShouldBe(ServerTestHost.SampleVideoBytes.Length);
            (await partial.Content.ReadAsByteArrayAsync(ct)).ShouldBe(ServerTestHost.SampleVideoBytes[100..200]);
        }

        // Suffix range (last 32 bytes) -> 206 with exact trailing bytes
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/libraries/main/stream/2024-09/B.MOV"))
        {
            req.Headers.Range = new RangeHeaderValue(null, 32);
            HttpResponseMessage suffix = await client.SendAsync(req, ct);
            suffix.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
            (await suffix.Content.ReadAsByteArrayAsync(ct)).ShouldBe(ServerTestHost.SampleVideoBytes[^32..]);
        }

        // Unsatisfiable range -> 416
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/libraries/main/stream/2024-09/B.MOV"))
        {
            req.Headers.Range = new RangeHeaderValue(5000, 6000);
            HttpResponseMessage invalid = await client.SendAsync(req, ct);
            invalid.StatusCode.ShouldBe(HttpStatusCode.RequestedRangeNotSatisfiable);
        }

        // Traversal rejected on stream endpoint
        HttpResponseMessage traversal = await client.GetAsync("/api/libraries/main/stream/%2e%2e%2fsecret.txt", ct);
        traversal.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (JsonDocument doc = JsonDocument.Parse(await traversal.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PATH_TRAVERSAL_REJECTED");
        }
    }

    [Fact]
    public async Task FileEndpoint_HonorsETagWith304NotModified()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage first = await client.GetAsync("/api/libraries/main/files/2024-08/A.JPG", ct);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        first.Headers.ETag.ShouldNotBeNull();
        first.Content.Headers.LastModified.ShouldNotBeNull();

        using var secondReq = new HttpRequestMessage(HttpMethod.Get, "/api/libraries/main/files/2024-08/A.JPG");
        secondReq.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(first.Headers.ETag!.Tag));
        HttpResponseMessage second = await client.SendAsync(secondReq, ct);
        second.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }
}
