using System.Net;
using System.Net.Http.Json;
using System.Text;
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

namespace PicHarbor.Server.Tests;

internal sealed class ServerTestHost : IAsyncDisposable
{
    public const string TestPassword = "test-server-password-123";
    public static readonly byte[] SamplePhotoBytes = Encoding.UTF8.GetBytes("FAKE-JPEG-BYTES-FOR-TEST");

    private readonly WebApplication app;
    public string TempRoot { get; }
    public string LibraryPath { get; }
    public string OutsideSecretPath { get; }
    public Uri BaseAddress { get; }

    private ServerTestHost(WebApplication app, string tempRoot, string libraryPath, string outsideSecretPath, Uri baseAddress)
    {
        this.app = app;
        TempRoot = tempRoot;
        LibraryPath = libraryPath;
        OutsideSecretPath = outsideSecretPath;
        BaseAddress = baseAddress;
    }

    public static async Task<ServerTestHost> StartAsync(CancellationToken ct = default)
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "picharbor-server-tests-" + Guid.NewGuid().ToString("N"));
        string libraryPath = Path.Combine(tempRoot, "library");
        Directory.CreateDirectory(libraryPath);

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
                opts.Libraries =
                [
                    new LibraryRootConfig { Id = "main", Name = "Fixture Library", Path = libraryPath }
                ];
            },
            overrideUrls: ["http://127.0.0.1:0"]);

        await app.StartAsync(ct);

        IServer server = app.Services.GetRequiredService<IServer>();
        IServerAddressesFeature addresses = server.Features.Get<IServerAddressesFeature>()!;
        Uri baseAddress = new(addresses.Addresses.First());

        return new ServerTestHost(app, tempRoot, libraryPath, outsideSecretPath, baseAddress);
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
            // Best-effort temp cleanup (SQLite pool handle release on Windows).
        }
    }

    private static void SeedLibrary(string libraryPath)
    {
        string photoRel = Path.Combine("2024-08", "A.JPG");
        string videoRel = Path.Combine("2024-09", "B.MOV");
        string shotRel = Path.Combine("2023-01", "Screenshot_C.PNG");

        string photoFull = Path.Combine(libraryPath, photoRel);
        Directory.CreateDirectory(Path.GetDirectoryName(photoFull)!);
        File.WriteAllBytes(photoFull, SamplePhotoBytes);

        string videoFull = Path.Combine(libraryPath, videoRel);
        Directory.CreateDirectory(Path.GetDirectoryName(videoFull)!);
        File.WriteAllBytes(videoFull, Encoding.UTF8.GetBytes("FAKE-MOV"));

        string shotFull = Path.Combine(libraryPath, shotRel);
        Directory.CreateDirectory(Path.GetDirectoryName(shotFull)!);
        File.WriteAllBytes(shotFull, Encoding.UTF8.GetBytes("FAKE-PNG"));

        using TransferJournal journal = TransferJournal.Open(libraryPath);
        AddRow(journal, "/DCIM/100APPLE/A.JPG", SamplePhotoBytes.Length, photoRel,
            new MediaMetadata(new DateTime(2024, 8, 15, 12, 0, 0), 37.7749, -122.4194, "Apple", "iPhone 15 Pro"));
        AddRow(journal, "/DCIM/100APPLE/B.MOV", 8, videoRel,
            new MediaMetadata(new DateTime(2024, 9, 20, 8, 0, 0), null, null, "Sony", "A7IV"));
        AddRow(journal, "/DCIM/100APPLE/Screenshot_C.PNG", 8, shotRel,
            new MediaMetadata(new DateTime(2023, 1, 10, 0, 0, 0), null, null, null, null));
    }

    private static void AddRow(TransferJournal journal, string sourcePath, long size, string destRel, MediaMetadata metadata)
    {
        var file = new RemoteFile(sourcePath, size, null);
        journal.EnsurePending(file);
        journal.MarkDone(file.Path, file.Size, destRel, metadata, DateTimeOffset.UtcNow);
    }
}
