using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Device;
using PicHarbor.Core.GooglePhotos;
using PicHarbor.Core.Journal;
using PicHarbor.Core.Organize;
using PicHarbor.Core.Storage;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;
using Shouldly;
using Xunit;

namespace PicHarbor.Server.Tests;

public sealed class WebV2BackendTests
{
    [Fact]
    public async Task SettingsAndRoots_DiscoverSwitchAddRemoveAndChangePassword()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), "picharbor-v2-roots-" + Guid.NewGuid().ToString("N"));
        string driveCArchive = Path.Combine(tempDir, "C_PicHarbor");
        string driveDArchive = Path.Combine(tempDir, "D_PicHarbor");
        string customStorageRoot = Path.Combine(tempDir, "ExtraDrive");
        Directory.CreateDirectory(driveCArchive);
        Directory.CreateDirectory(driveDArchive);
        Directory.CreateDirectory(customStorageRoot);

        try
        {
            var fakeDiscovery = new FakeVolumeDiscoveryProvider(
                isWindows: true,
                volumes:
                [
                    new LibraryVolumeInfo("C:", "OS", driveCArchive, 500L * 1024 * 1024 * 1024, 50L * 1024 * 1024 * 1024, HasExistingLibrary: false, IsSystemDrive: true, IsActiveTarget: false),
                    new LibraryVolumeInfo("D:", "Data", driveDArchive, 2000L * 1024 * 1024 * 1024, 900L * 1024 * 1024 * 1024, HasExistingLibrary: true, IsSystemDrive: false, IsActiveTarget: false)
                ]);

            await using ServerTestHost host = await ServerTestHost.StartAsync(
                ct,
                configureServices: s => s.Replace(ServiceDescriptor.Singleton<IVolumeDiscoveryProvider>(fakeDiscovery)),
                configureOptions: opts => opts.Libraries = []);

            using HttpClient client = host.CreateClient(out _);
            (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // GET /api/settings reports discovered drives; D: is primary because it has an existing archive
            HttpResponseMessage settingsResp = await client.GetAsync("/api/settings", ct);
            settingsResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await settingsResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("primaryRootId").GetString().ShouldBe("drive-d");
                doc.RootElement.GetProperty("roots").GetArrayLength().ShouldBe(2);
            }

            // Switch primary root to C:
            HttpResponseMessage switchResp = await client.PostAsJsonAsync("/api/settings/primary-root", new { rootId = "drive-c" }, ct);
            switchResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await switchResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("primaryRootId").GetString().ShouldBe("drive-c");
            }

            // Built-in drive cannot be deleted -> 409 CANNOT_REMOVE_BUILTIN_ROOT
            HttpResponseMessage delBuiltIn = await client.DeleteAsync("/api/settings/roots/drive-c", ct);
            delBuiltIn.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            using (JsonDocument doc = JsonDocument.Parse(await delBuiltIn.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("CANNOT_REMOVE_BUILTIN_ROOT");
            }

            // Add custom storage root -> 201, then delete -> 200
            HttpResponseMessage addResp = await client.PostAsJsonAsync("/api/settings/roots", new { path = customStorageRoot, name = "NAS Mount" }, ct);
            addResp.StatusCode.ShouldBe(HttpStatusCode.Created);
            string addedId;
            using (JsonDocument doc = JsonDocument.Parse(await addResp.Content.ReadAsStringAsync(ct)))
            {
                addedId = doc.RootElement.GetProperty("id").GetString()!;
                doc.RootElement.GetProperty("rootPath").GetString()!.ShouldEndWith(Path.Combine("Pictures", "PicHarbor"));
            }

            (await client.DeleteAsync($"/api/settings/roots/{addedId}", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Change password: wrong current -> 401, short new -> 400, valid -> 200 and login works with new password
            (await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = "wrong", newPassword = "new-strong-password" }, ct))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = ServerTestHost.TestPassword, newPassword = "short" }, ct))
                .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = ServerTestHost.TestPassword, newPassword = "new-strong-password-99" }, ct))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            using HttpClient fresh = host.CreateClient(out _);
            (await host.LoginAsync(fresh, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await host.LoginAsync(fresh, "new-strong-password-99", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task BackupTask_RejectsPrimaryRootWithInsufficientFreeSpace()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempDir = Path.Combine(Path.GetTempPath(), "picharbor-v2-lowspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var fakeDiscovery = new FakeVolumeDiscoveryProvider(
                isWindows: true,
                volumes:
                [
                    new LibraryVolumeInfo("D:", "FullDrive", tempDir, TotalBytes: 100L * 1024 * 1024 * 1024, AvailableFreeBytes: 64L * 1024 * 1024, HasExistingLibrary: true, IsSystemDrive: false, IsActiveTarget: true)
                ]);

            await using ServerTestHost host = await ServerTestHost.StartAsync(
                ct,
                configureServices: s => s.Replace(ServiceDescriptor.Singleton<IVolumeDiscoveryProvider>(fakeDiscovery)),
                configureOptions: opts => opts.Libraries = []);

            using HttpClient client = host.CreateClient(out _);
            (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Omit libraryId -> targets primary root -> fails with INSUFFICIENT_PRIMARY_SPACE
            HttpResponseMessage resp = await client.PostAsJsonAsync("/api/tasks/iphone-backup", new { }, ct);
            resp.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            doc.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("INSUFFICIENT_PRIMARY_SPACE");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ThumbnailEncoder_AreaAveragingReducesAliasingOnHighFrequencyCheckerboard()
    {
        // 512x512 1-pixel black/white checkerboard (true average luminance = 127.5 everywhere)
        const int srcSize = 512;
        const int dstSize = 120;
        byte[] src = new byte[srcSize * srcSize * 4];
        for (int y = 0; y < srcSize; y++)
        {
            for (int x = 0; x < srcSize; x++)
            {
                byte v = ((x + y) & 1) == 0 ? (byte)0 : (byte)255;
                int idx = (y * srcSize + x) * 4;
                src[idx] = v;
                src[idx + 1] = v;
                src[idx + 2] = v;
                src[idx + 3] = 255;
            }
        }

        (byte[] areaPixels, int w, int h) = StbThumbnailEncoder.ResizeToMax(src, srcSize, srcSize, dstSize);
        w.ShouldBe(dstSize);
        h.ShouldBe(dstSize);

        // Compare pixel luminance standard deviation against naive single-pass bilinear sampling
        byte[] bilinearPixels = NaiveBilinearDownscale(src, srcSize, srcSize, dstSize, dstSize);
        double areaStdDev = ComputeLuminanceStdDev(areaPixels);
        double bilinearStdDev = ComputeLuminanceStdDev(bilinearPixels);

        areaStdDev.ShouldBeLessThan(5.0);
        bilinearStdDev.ShouldBeGreaterThan(25.0);
        areaStdDev.ShouldBeLessThan(bilinearStdDev * 0.2);
        ServerThumbnailService.CacheVersion.ShouldBe("v2");
    }

    [Fact]
    public async Task LivePhotoPair_ExposesLiveVideoContractAndStreamsMovWithRange()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ServerTestHost host = await ServerTestHost.StartAsync(ct);

        // Seed an iPhone Live Photo pair (HEIC + MOV sharing directory & stem) into the fixture library
        string monthDir = Path.Combine(host.LibraryPath, "2026-03");
        Directory.CreateDirectory(monthDir);
        string stillRel = "2026-03/IMG_9001.HEIC";
        string movRel = "2026-03/IMG_9001.MOV";
        await File.WriteAllBytesAsync(Path.Combine(monthDir, "IMG_9001.HEIC"), ServerTestHost.SamplePhotoBytes, ct);
        await File.WriteAllBytesAsync(Path.Combine(monthDir, "IMG_9001.MOV"), ServerTestHost.SampleVideoBytes, ct);

        using (TransferJournal journal = TransferJournal.Open(host.LibraryPath))
        {
            var captured = new DateTimeOffset(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);
            var stillFile = new RemoteFile("/DCIM/100APPLE/IMG_9001.HEIC", ServerTestHost.SamplePhotoBytes.Length, captured);
            journal.EnsurePending(stillFile);
            journal.MarkDone(stillFile.Path, stillFile.Size, stillRel, new MediaMetadata(captured.UtcDateTime, null, null, "Apple", "iPhone 16 Pro"), captured);

            var movFile = new RemoteFile("/DCIM/100APPLE/IMG_9001.MOV", ServerTestHost.SampleVideoBytes.Length, captured);
            journal.EnsurePending(movFile);
            journal.MarkDone(movFile.Path, movFile.Size, movRel, new MediaMetadata(captured.UtcDateTime, null, null, "Apple", "iPhone 16 Pro"), captured);
        }

        using HttpClient client = host.CreateClient(out _);
        (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Gallery exposes still with liveVideo info and hides companion MOV from the grid
        HttpResponseMessage galleryResp = await client.GetAsync("/api/libraries/main/gallery?page=1&pageSize=50", ct);
        galleryResp.StatusCode.ShouldBe(HttpStatusCode.OK);
        string streamUrl;
        using (JsonDocument doc = JsonDocument.Parse(await galleryResp.Content.ReadAsStringAsync(ct)))
        {
            List<JsonElement> items = doc.RootElement.GetProperty("items").EnumerateArray().ToList();
            items.Any(i => i.GetProperty("relativePath").GetString() == movRel).ShouldBeFalse();

            JsonElement stillItem = items.Single(i => i.GetProperty("relativePath").GetString() == stillRel);
            stillItem.GetProperty("isLivePhoto").GetBoolean().ShouldBeTrue();
            JsonElement liveVideo = stillItem.GetProperty("liveVideo");
            liveVideo.GetProperty("relativePath").GetString().ShouldBe(movRel);
            streamUrl = liveVideo.GetProperty("streamUrl").GetString()!;
        }

        // Stream the paired MOV via Range request -> 206 Partial Content
        using var rangeReq = new HttpRequestMessage(HttpMethod.Get, streamUrl);
        rangeReq.Headers.Range = new RangeHeaderValue(0, 63);
        HttpResponseMessage rangeResp = await client.SendAsync(rangeReq, ct);
        rangeResp.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        (await rangeResp.Content.ReadAsByteArrayAsync(ct)).Length.ShouldBe(64);
    }

    [Fact]
    public async Task GooglePhotosWebFlow_AuthProxySubfoldersEstimateSyncAndLogout()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fakeEngine = new CapturingFakeGooglePhotosEngine();
        string dataDir = Path.Combine(Path.GetTempPath(), "picharbor-gp-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);

        try
        {
            await using ServerTestHost host = await ServerTestHost.StartAsync(
                ct,
                configureServices: s => s.Replace(ServiceDescriptor.Singleton<IGooglePhotosEngine>(fakeEngine)),
                configureOptions: opts => opts.DataDir = dataDir);

            using HttpClient client = host.CreateClient(out _);
            (await host.LoginAsync(client, ServerTestHost.TestPassword, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // 1. Auth status initially disconnected with EmbeddedSetup authUrl
            HttpResponseMessage st0 = await client.GetAsync("/api/google-photos/auth/status", ct);
            st0.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await st0.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("connected").GetBoolean().ShouldBeFalse();
                doc.RootElement.GetProperty("authUrl").GetString().ShouldBe(GooglePhotosCredentialStore.EmbeddedSetupUrl);
            }

            // 2. Login via oauth_token cookie -> exchanges and persists protected google-photos-auth.dat
            HttpResponseMessage loginResp = await client.PostAsJsonAsync("/api/google-photos/auth/login", new
            {
                oAuthCookie = "oauth2_4/fake-cookie-token",
                proxy = "http://127.0.0.1:7890"
            }, ct);
            loginResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await loginResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("connected").GetBoolean().ShouldBeTrue();
                doc.RootElement.GetProperty("email").GetString().ShouldBe("tester@example.com");
            }

            File.Exists(Path.Combine(dataDir, GooglePhotosCredentialStore.AuthFileName)).ShouldBeTrue();
            string settingsJson = File.Exists(Path.Combine(dataDir, ServerSettingsStore.SettingsFileName))
                ? await File.ReadAllTextAsync(Path.Combine(dataDir, ServerSettingsStore.SettingsFileName), ct)
                : "";
            settingsJson.ShouldNotContain("exchanged-secret-token");

            // 3. Proxy test & save
            HttpResponseMessage proxyResp = await client.PostAsJsonAsync("/api/google-photos/proxy", new { proxy = "7890" }, ct);
            proxyResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await proxyResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("proxy").GetString().ShouldBe("http://127.0.0.1:7890");
            }

            // 4. Subfolders + Estimate
            HttpResponseMessage subResp = await client.GetAsync("/api/google-photos/subfolders?libraryId=main", ct);
            subResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await subResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("subfolders").GetArrayLength().ShouldBeGreaterThan(0);
            }

            HttpResponseMessage estResp = await client.PostAsJsonAsync("/api/google-photos/estimate", new
            {
                libraryId = "main",
                scopeMode = "all",
                selectedSubfolders = new[] { "2024-08" }
            }, ct);
            estResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (JsonDocument doc = JsonDocument.Parse(await estResp.Content.ReadAsStringAsync(ct)))
            {
                doc.RootElement.GetProperty("totalFiles").GetInt32().ShouldBeGreaterThan(0);
            }

            // 5. Start sync task without passing authData -> uses persisted credential + albumMode + filters
            HttpResponseMessage syncResp = await client.PostAsJsonAsync("/api/tasks/google-photos-sync", new
            {
                libraryId = "main",
                albumMode = "year-month",
                selectedSubfolders = new[] { "2024-08" }
            }, ct);
            syncResp.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            string taskId = JsonDocument.Parse(await syncResp.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("taskId").GetString()!;
            JsonElement terminal = await BackupTaskEndpointsTests.WaitForTerminalStateAsync(client, taskId, ct);
            terminal.GetProperty("state").GetString().ShouldBe("Completed");

            fakeEngine.LastSyncConfig.ShouldNotBeNull();
            fakeEngine.LastSyncConfig!.AuthData.ShouldContain("exchanged-secret-token");
            fakeEngine.LastSyncConfig.AlbumMode.ShouldBe(GooglePhotosAlbumMode.AutoParentDir);
            fakeEngine.LastSyncConfig.Filters.ShouldNotBeNull();
            fakeEngine.LastSyncConfig.Filters!.HasSubfolderFilter.ShouldBeTrue();

            // 6. Logout clears persisted credential file
            (await client.PostAsync("/api/google-photos/auth/logout", null, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            File.Exists(Path.Combine(dataDir, GooglePhotosCredentialStore.AuthFileName)).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(dataDir))
            {
                Directory.Delete(dataDir, recursive: true);
            }
        }
    }

    private static byte[] NaiveBilinearDownscale(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        byte[] dst = new byte[dstW * dstH * 4];
        double xRatio = (double)srcW / dstW;
        double yRatio = (double)srcH / dstH;
        for (int y = 0; y < dstH; y++)
        {
            double sy = (y + 0.5) * yRatio - 0.5;
            int y0 = Math.Clamp((int)Math.Floor(sy), 0, srcH - 1);
            int y1 = Math.Clamp(y0 + 1, 0, srcH - 1);
            double fy = Math.Clamp(sy - y0, 0, 1);
            for (int x = 0; x < dstW; x++)
            {
                double sx = (x + 0.5) * xRatio - 0.5;
                int x0 = Math.Clamp((int)Math.Floor(sx), 0, srcW - 1);
                int x1 = Math.Clamp(x0 + 1, 0, srcW - 1);
                double fx = Math.Clamp(sx - x0, 0, 1);
                int idx00 = (y0 * srcW + x0) * 4;
                int idx10 = (y0 * srcW + x1) * 4;
                int idx01 = (y1 * srcW + x0) * 4;
                int idx11 = (y1 * srcW + x1) * 4;
                int dstIdx = (y * dstW + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    double top = src[idx00 + c] * (1 - fx) + src[idx10 + c] * fx;
                    double bot = src[idx01 + c] * (1 - fx) + src[idx11 + c] * fx;
                    dst[dstIdx + c] = (byte)Math.Clamp((int)Math.Round(top * (1 - fy) + bot * fy), 0, 255);
                }
            }
        }

        return dst;
    }

    private static double ComputeLuminanceStdDev(byte[] rgba)
    {
        int count = rgba.Length / 4;
        double sum = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            sum += rgba[i];
        }

        double mean = sum / count;
        double sq = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            double d = rgba[i] - mean;
            sq += d * d;
        }

        return Math.Sqrt(sq / count);
    }

    private sealed class FakeVolumeDiscoveryProvider(bool isWindows, IReadOnlyList<LibraryVolumeInfo> volumes) : IVolumeDiscoveryProvider
    {
        public bool IsWindows => isWindows;

        public IReadOnlyList<LibraryVolumeInfo> DiscoverWindowsVolumes(string? activeDriveLetter = null) => volumes;

        public (long TotalBytes, long AvailableFreeBytes) QuerySpace(string path) => (1000L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024);

        public string GetDefaultHomeRoot() => Path.GetTempPath();
    }

    private sealed class CapturingFakeGooglePhotosEngine : IGooglePhotosEngine
    {
        public GooglePhotosSyncConfig? LastSyncConfig { get; private set; }

        public Task<GooglePhotosProxyTestResult> TestProxyAsync(string? proxy, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosProxyTestResult(true, 12, "Proxy OK", "http://127.0.0.1:7890"));

        public Task<GooglePhotosAuthTestResult> TestAuthAsync(GooglePhotosSyncConfig config, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GooglePhotosAuthTestResult(
                Success: true,
                Email: "tester@example.com",
                ErrorMessage: null,
                ExchangedAuthData: "androidId=fake&Email=tester%40example.com&Token=exchanged-secret-token"));

        public GooglePhotosUploadPlan PrepareUpload(
            string? archivePath,
            GooglePhotosSyncConfig config,
            CancellationToken cancellationToken = default,
            IProgress<GooglePhotosPreparationProgress>? progress = null) =>
            throw new NotSupportedException();

        public Task<GooglePhotosSyncResult> SyncAsync(
            string archivePath,
            GooglePhotosSyncConfig config,
            IProgress<GooglePhotosProgressSnapshot>? progress = null,
            Action<string>? onLog = null,
            Action<GooglePhotosProgressEvent>? onItemProcessed = null,
            CancellationToken cancellationToken = default,
            GooglePhotosUploadPlan? precomputedPlan = null)
        {
            LastSyncConfig = config;
            return Task.FromResult(new GooglePhotosSyncResult(
                UploadedCount: 1,
                SkippedCount: 0,
                FailedCount: 0,
                BytesUploaded: 100,
                UploadedMediaKeys: new Dictionary<string, string>()));
        }
    }
}
