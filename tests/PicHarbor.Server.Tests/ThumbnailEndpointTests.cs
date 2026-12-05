using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.Server.Media;
using Shouldly;
using StbImageSharp;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class ThumbnailEndpointTests
{
    [Fact]
    public async Task Thumbnails_DecodeJpegAndPng_RespectMaxDimension_AndCacheWith304()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // 1. JPEG thumbnail at sm (240px max)
        HttpResponseMessage jpgResp = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/A.JPG?size=sm", ct);
        jpgResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        jpgResp.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        jpgResp.Headers.ETag.ShouldNotBeNull();
        jpgResp.Headers.CacheControl!.Private.ShouldBeTrue();

        byte[] jpgThumbBytes = await jpgResp.Content.ReadAsByteArrayAsync(ct);
        ImageResult jpgDecoded = ImageResult.FromMemory(jpgThumbBytes, ColorComponents.RedGreenBlueAlpha);
        jpgDecoded.Width.ShouldBeLessThanOrEqualTo(240);
        jpgDecoded.Height.ShouldBeLessThanOrEqualTo(240);

        // Verify disk cache file exists and is NOT regenerated on conditional 304 request.
        string[] cacheFiles = Directory.GetFiles(host.ThumbnailCacheDir, "*.jpg", SearchOption.AllDirectories);
        cacheFiles.Length.ShouldBe(1);
        DateTime cacheWriteTime = File.GetLastWriteTimeUtc(cacheFiles[0]);

        using var conditionalReq = new HttpRequestMessage(HttpMethod.Get, "/api/libraries/main/thumbnails/2024-08/A.JPG?size=sm");
        conditionalReq.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(jpgResp.Headers.ETag!.Tag));
        HttpResponseMessage notModified = await client.SendAsync(conditionalReq, ct);
        notModified.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        File.GetLastWriteTimeUtc(cacheFiles[0]).ShouldBe(cacheWriteTime);

        // 2. PNG thumbnail at md (480px max, portrait 600x1200 -> height <= 480)
        HttpResponseMessage pngResp = await client.GetAsync("/api/libraries/main/thumbnails/2023-01/Screenshot_C.PNG?size=md", ct);
        pngResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        ImageResult pngDecoded = ImageResult.FromMemory(await pngResp.Content.ReadAsByteArrayAsync(ct), ColorComponents.RedGreenBlueAlpha);
        pngDecoded.Width.ShouldBeLessThanOrEqualTo(480);
        pngDecoded.Height.ShouldBeLessThanOrEqualTo(480);
    }

    [Fact]
    public async Task Thumbnails_HeicDecoderSeam_ConvertsToWebpAndCaches()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeHeic = new FakeHeicDecoder(ServerTestHost.SamplePhotoBytes);
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IHeicDecoder>(fakeHeic)));
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage first = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/D.HEIC?size=sm", ct);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        first.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        ImageResult decoded = ImageResult.FromMemory(await first.Content.ReadAsByteArrayAsync(ct), ColorComponents.RedGreenBlueAlpha);
        decoded.Width.ShouldBeLessThanOrEqualTo(240);
        decoded.Height.ShouldBeLessThanOrEqualTo(240);

        // Second request hits disk cache without re-invoking IHeicDecoder.
        HttpResponseMessage second = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/D.HEIC?size=sm", ct);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeHeic.Calls.ShouldBe(1);

        // xl (2048px) preset supported for lightbox viewing of HEIC photos
        HttpResponseMessage xl = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/D.HEIC?size=xl", ct);
        xl.StatusCode.ShouldBe(HttpStatusCode.OK);
        xl.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
    }

    [Fact]
    public async Task Thumbnails_RgbaHeicDecoderFastPath_AndVideoPosterSeam_EncodeAndCache()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeRgbaHeic = new FakeRgbaHeicDecoder();
        var fakeVideo = new FakeVideoPosterProcessor(ServerTestHost.SamplePhotoBytes);
        await using ServerTestHost host = await ServerTestHost.StartAsync(
            ct,
            configureServices: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<IHeicDecoder>(fakeRgbaHeic));
                services.Replace(ServiceDescriptor.Singleton<IVideoMediaProcessor>(fakeVideo));
            });
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Direct RGBA HEIC decode path (no PNG roundtrip)
        HttpResponseMessage heicResp = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/D.HEIC?size=md", ct);
        heicResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        heicResp.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        fakeRgbaHeic.RgbaCalls.ShouldBe(1);

        // Video poster extraction via IVideoMediaProcessor + disk caching
        HttpResponseMessage poster1 = await client.GetAsync("/api/libraries/main/thumbnails/2024-09/B.MOV?size=sm", ct);
        poster1.StatusCode.ShouldBe(HttpStatusCode.OK);
        poster1.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        ImageResult decodedPoster = ImageResult.FromMemory(await poster1.Content.ReadAsByteArrayAsync(ct), ColorComponents.RedGreenBlueAlpha);
        decodedPoster.Width.ShouldBeLessThanOrEqualTo(240);
        decodedPoster.Height.ShouldBeLessThanOrEqualTo(240);

        HttpResponseMessage poster2 = await client.GetAsync("/api/libraries/main/thumbnails/2024-09/B.MOV?size=sm", ct);
        poster2.StatusCode.ShouldBe(HttpStatusCode.OK);
        fakeVideo.PosterCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Thumbnails_RejectUnknownSizeTraversalAndUnsupportedMedia()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);
        using HttpClient client = host.CreateClient(out _);

        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Unknown size preset
        HttpResponseMessage badSize = await client.GetAsync("/api/libraries/main/thumbnails/2024-08/A.JPG?size=huge", ct);
        badSize.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (JsonDocument doc = JsonDocument.Parse(await badSize.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("INVALID_THUMBNAIL_SIZE");
        }

        // Encoded traversal rejected
        HttpResponseMessage traversal = await client.GetAsync("/api/libraries/main/thumbnails/%2e%2e%2fsecret.txt?size=sm", ct);
        traversal.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (JsonDocument doc = JsonDocument.Parse(await traversal.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("PATH_TRAVERSAL_REJECTED");
        }

        // Video file is unsupported by image thumbnail encoder -> 415 UNSUPPORTED_MEDIA
        HttpResponseMessage unsupported = await client.GetAsync("/api/libraries/main/thumbnails/2024-09/B.MOV?size=sm", ct);
        unsupported.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        using (JsonDocument doc = JsonDocument.Parse(await unsupported.Content.ReadAsStringAsync(ct)))
        {
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("UNSUPPORTED_MEDIA");
        }
    }

    private sealed class FakeHeicDecoder(byte[] decodedImageBytes) : IHeicDecoder
    {
        public int Calls { get; private set; }

        public Stream DecodeToImageStream(string heicPath)
        {
            Calls++;
            return new MemoryStream(decodedImageBytes, writable: false);
        }
    }

    private sealed class FakeRgbaHeicDecoder : IRgbaHeicDecoder
    {
        public int RgbaCalls { get; private set; }

        public DecodedRgbaImage DecodeToRgba(string heicPath)
        {
            RgbaCalls++;
            byte[] pixels = new byte[16 * 16 * 4];
            Array.Fill<byte>(pixels, 200);
            return new DecodedRgbaImage(pixels, 16, 16, OrientationApplied: true);
        }

        public Stream DecodeToImageStream(string heicPath) =>
            throw new NotSupportedException("Fast RGBA path should be used.");
    }

    private sealed class FakeVideoPosterProcessor(byte[] posterJpegBytes) : IVideoMediaProcessor
    {
        public int PosterCalls { get; private set; }

        public bool IsAvailable => true;

        public DetectedVideoCodec ProbeVideoCodec(string videoPath) => DetectedVideoCodec.Hevc;

        public bool TryExtractPosterFrame(string videoPath, Stream outputJpegStream)
        {
            PosterCalls++;
            outputJpegStream.Write(posterJpegBytes, 0, posterJpegBytes.Length);
            return true;
        }

        public Task<bool> TranscodeToH264Async(string inputPath, string outputMp4Path, CancellationToken ct) =>
            Task.FromResult(false);
    }
}
