using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using PicHarbor.Core.Device;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Server;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using StbImageWriteSharp;

namespace PicHarbor.Server.Tests;

internal sealed class ServerTestHost : IAsyncDisposable
{
    public const string TestPassword = "test-server-password-123";
    public static readonly byte[] SamplePhotoBytes = CreateJpegBytes(800, 600);
    public static readonly byte[] SamplePngBytes = CreatePngBytes(600, 1200);
    public static readonly byte[] SampleVideoBytes = Enumerable.Range(0, 1024).Select(i => (byte)(i % 251)).ToArray();

    private readonly WebApplication app;
    public string TempRoot { get; }
    public string LibraryPath { get; }
    public string ThumbnailCacheDir { get; }
    public string OutsideSecretPath { get; }
    public Uri BaseAddress { get; }
    public IServiceProvider Services => app.Services;

    private ServerTestHost(
        WebApplication app,
        string tempRoot,
        string libraryPath,
        string thumbnailCacheDir,
        string outsideSecretPath,
        Uri baseAddress)
    {
        this.app = app;
        TempRoot = tempRoot;
        LibraryPath = libraryPath;
        ThumbnailCacheDir = thumbnailCacheDir;
        OutsideSecretPath = outsideSecretPath;
        BaseAddress = baseAddress;
    }

    public static async Task<ServerTestHost> StartAsync(
        CancellationToken ct = default,
        Action<IServiceCollection>? configureServices = null,
        Action<ServerOptions>? configureOptions = null)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-server-tests-" + Guid.NewGuid().ToString("N"));
        string libraryPath = Path.Combine(tempRoot, "library");
        string thumbnailCacheDir = Path.Combine(tempRoot, "thumb-cache");
        string dataDir = Path.Combine(tempRoot, "data");
        Directory.CreateDirectory(libraryPath);
        Directory.CreateDirectory(thumbnailCacheDir);
        Directory.CreateDirectory(dataDir);

        string outsideSecretPath = Path.Combine(tempRoot, "secret.txt");
        await File.WriteAllTextAsync(outsideSecretPath, "OUTSIDE-SECRET", ct);

        SeedLibrary(libraryPath);

        string passwordHash = PasswordHasher.Hash(TestPassword, iterations: 10_000);
        WebApplication app = PicHarborServerApp.Build(
            Array.Empty<string>(),
            configureOptions: opts =>
            {
                opts.BindMode = ServerOptions.ModeLocal;
                opts.PasswordHash = passwordHash;
                opts.ThumbnailCacheDir = thumbnailCacheDir;
                opts.DataDir = dataDir;
                opts.Libraries =
                [
                    new LibraryRootConfig { Id = "main", Name = "Fixture Library", Path = libraryPath }
                ];
                configureOptions?.Invoke(opts);
            },
            overrideUrls: ["http://127.0.0.1:0"],
            configureServices: services =>
            {
                services.AddSingleton<IRemoteMoreRuntime>(new NoOpRemoteMoreRuntime(Path.Combine(dataDir, "services")));
                configureServices?.Invoke(services);
            });

        await app.StartAsync(ct);

        IServer server = app.Services.GetRequiredService<IServer>();
        IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()!;
        Uri baseAddress = new(addresses.Addresses.First());

        return new ServerTestHost(app, tempRoot, libraryPath, thumbnailCacheDir, outsideSecretPath, baseAddress);
    }

    public HttpClient CreateClient(out CookieContainer cookies)
    {
        cookies = new CookieContainer();
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = cookies,
            AllowAutoRedirect = false
        };
        return new HttpClient(handler) { BaseAddress = BaseAddress };
    }

    public async Task<HttpResponseMessage> LoginAsync(HttpClient client, string password, CancellationToken ct = default) =>
        await client.PostAsJsonAsync("/api/auth/login", new { password }, ct);

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        try
        {
            if (Directory.Exists(TempRoot))
            {
                Directory.Delete(TempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private static byte[] CreateJpegBytes(int width, int height)
    {
        byte[] rgba = FillRgba(width, height, 70, 130, 180);
        using var ms = new MemoryStream();
        new ImageWriter().WriteJpg(rgba, width, height, ColorComponents.RedGreenBlueAlpha, ms, 90);
        return ms.ToArray();
    }

    private static byte[] CreatePngBytes(int width, int height)
    {
        byte[] rgba = FillRgba(width, height, 46, 139, 87);
        using var ms = new MemoryStream();
        new ImageWriter().WritePng(rgba, width, height, ColorComponents.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    private static byte[] FillRgba(int width, int height, byte r, byte g, byte b)
    {
        byte[] buf = new byte[width * height * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = r;
            buf[i + 1] = g;
            buf[i + 2] = b;
            buf[i + 3] = 255;
        }
        return buf;
    }

    private static void SeedLibrary(string libraryPath)
    {
        string photoRel = Path.Combine("2024-08", "A.JPG");
        string videoRel = Path.Combine("2024-09", "B.MOV");
        string shotRel = Path.Combine("2023-01", "Screenshot_C.PNG");
        string heicRel = Path.Combine("2024-08", "D.HEIC");

        string photoFull = Path.Combine(libraryPath, photoRel);
        Directory.CreateDirectory(Path.GetDirectoryName(photoFull)!);
        File.WriteAllBytes(photoFull, SamplePhotoBytes);

        string videoFull = Path.Combine(libraryPath, videoRel);
        Directory.CreateDirectory(Path.GetDirectoryName(videoFull)!);
        File.WriteAllBytes(videoFull, SampleVideoBytes);

        string shotFull = Path.Combine(libraryPath, shotRel);
        Directory.CreateDirectory(Path.GetDirectoryName(shotFull)!);
        File.WriteAllBytes(shotFull, SamplePngBytes);

        // Placeholder HEIC file on disk for exercising the IHeicDecoder seam in tests.
        string heicFull = Path.Combine(libraryPath, heicRel);
        File.WriteAllBytes(heicFull, [0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x68, 0x65, 0x69, 0x63]);

        using TransferJournal journal = TransferJournal.Open(libraryPath);
        AddRow(journal, "/DCIM/100APPLE/A.JPG", SamplePhotoBytes.Length, photoRel,
            new MediaMetadata(new DateTime(2024, 8, 15, 12, 0, 0), 37.7749, -122.4194, "Apple", "iPhone 15 Pro"));
        AddRow(journal, "/DCIM/100APPLE/B.MOV", SampleVideoBytes.Length, videoRel,
            new MediaMetadata(new DateTime(2024, 9, 20, 8, 0, 0), null, null, "Sony", "A7IV"));
        AddRow(journal, "/DCIM/100APPLE/Screenshot_C.PNG", SamplePngBytes.Length, shotRel,
            new MediaMetadata(new DateTime(2023, 1, 10, 0, 0, 0), null, null, null, null));
    }

    private static void AddRow(TransferJournal journal, string sourcePath, long size, string destRel, MediaMetadata metadata)
    {
        var file = new RemoteFile(sourcePath, size, null);
        journal.EnsurePending(file);
        journal.MarkDone(file.Path, file.Size, destRel, metadata, DateTimeOffset.UtcNow);
    }

    private sealed class NoOpRemoteMoreRuntime(string dataDirectory) : IRemoteMoreRuntime
    {
        public string DataDirectory => dataDirectory;

        public Task<JsonObject> CallAsync(string action, JsonObject? payload = null, CancellationToken ct = default) =>
            Task.FromResult(new JsonObject { ["ok"] = false, ["error"] = "TEST_STUB" });
    }
}
