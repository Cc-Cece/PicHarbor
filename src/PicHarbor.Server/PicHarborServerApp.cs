using Microsoft.Extensions.FileProviders;
using PicHarbor.AppServices.Abstractions;
using PicHarbor.AppServices.AndroidBackup;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.AppServices.Modules;
using PicHarbor.AppServices.Search;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.GooglePhotos;
using PicHarbor.Server.Media;
using PicHarbor.Server.Runtime;
using PicHarbor.Server.Storage;
using PicHarbor.Server.Tasks;
using PicHarbor.Server.Vault;
using PicHarbor.Server.WatchFolder;

namespace PicHarbor.Server;

public static class PicHarborServerApp
{
    public static WebApplication Build(
        string[] args,
        Action<ServerOptions>? configureOptions = null,
        string[]? overrideUrls = null,
        Action<IServiceCollection>? configureServices = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

        var options = new ServerOptions();
        builder.Configuration.GetSection(ServerOptions.SectionName).Bind(options);
        configureOptions?.Invoke(options);

        // Apply env password pre-provisioning (PICHARBOR_PASSWORD) if no password is stored yet.
        var settingsStore = new ServerSettingsStore(options);
        ServerLaunchManager.TryApplyEnvPasswordPreProvision(options, settingsStore);
        PersistedServerSettings persisted = settingsStore.Snapshot();
        ServerOnlySettings? persistedServerOnly = persisted.ServerOnly;
        bool initialized = ServerLaunchManager.IsInitialized(options, persisted);

        // Apply persisted network settings (ListenPort / BindMode) unless explicitly overridden by CLI or environment variable.
        ServerCliOptions parsedCli = ServerCliOptions.Parse(args);
        bool hasEnvPort = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"{ServerOptions.SectionName}__Port"));
        bool hasEnvBind = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable($"{ServerOptions.SectionName}__BindMode"));
        if (!parsedCli.PortOverride.HasValue && !hasEnvPort
            && persistedServerOnly?.ListenPort is >= 1 and <= 65535)
        {
            options.Port = persistedServerOnly.ListenPort.Value;
        }
        if (!initialized)
        {
            // Uninitialized server unconditionally listens on 0.0.0.0 so the setup wizard can be reached from LAN or localhost.
            options.BindMode = ServerOptions.ModeServer;
        }
        else if (string.IsNullOrWhiteSpace(parsedCli.BindOverride) && !hasEnvBind
            && !string.IsNullOrWhiteSpace(persistedServerOnly?.BindMode)
            && (persistedServerOnly.BindMode.Equals(ServerOptions.ModeLocal, StringComparison.OrdinalIgnoreCase)
                || persistedServerOnly.BindMode.Equals(ServerOptions.ModeServer, StringComparison.OrdinalIgnoreCase)))
        {
            options.BindMode = persistedServerOnly.BindMode.ToLowerInvariant();
        }

        if (initialized)
        {
            ValidateOptions(options, persisted.PasswordHash);
        }
        EmbeddedBundleExtractor.EnsureExtracted(options.ResolveDataDir());

        string[] urls = overrideUrls is { Length: > 0 }
            ? overrideUrls
            : [$"http://{options.ResolveBindHost()}:{options.Port}"];
        builder.WebHost.UseUrls(urls);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(settingsStore);
        builder.Services.AddSingleton<ServerLaunchRuntimeState>();
        builder.Services.AddSingleton(new ServerUpdateEnvironment(StartupArgs: args));
        builder.Services.AddSingleton<ServerSelfUpdateService>();
        builder.Services.AddHostedService<ServerUpdateStartupHostedService>();
        builder.Services.AddSingleton<ApiTokenService>();
        builder.Services.AddSingleton<UnlockSessionLeaseStore>();
        builder.Services.AddHostedService<VaultLeaseReaperService>();
        builder.Services.AddHostedService<WatchFolderBackgroundService>();
        builder.Services.AddSingleton<AutomationBackgroundService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AutomationBackgroundService>());
        builder.Services.AddSingleton<IVolumeDiscoveryProvider, SystemVolumeDiscoveryProvider>();
        builder.Services.AddSingleton<ISetupOriginChecker, DefaultSetupOriginChecker>();
        builder.Services.AddSingleton(sp => new ServerPasswordStore(options, sp.GetRequiredService<ServerSettingsStore>()));
        builder.Services.AddSingleton(new SessionStore(
            TimeSpan.FromHours(options.SessionTtlHours),
            persistencePath: Path.Combine(options.ResolveDataDir(), SessionStore.FileName)));
        builder.Services.AddSingleton(sp => new LibraryRootRegistry(
            options.Libraries,
            sp.GetRequiredService<ServerSettingsStore>(),
            sp.GetRequiredService<IVolumeDiscoveryProvider>()));
        builder.Services.AddSingleton<ISearchCatalogReader, ArchiveSearchCatalogReader>();
        builder.Services.AddSingleton<IHeicDecoder, LibHeifNativeDecoder>();
        builder.Services.AddSingleton<IVideoMediaProcessor, FfmpegVideoMediaProcessor>();
        builder.Services.AddSingleton<IImageThumbnailEncoder, StbThumbnailEncoder>();
        builder.Services.AddSingleton(sp => new ServerThumbnailService(
            sp.GetRequiredService<IImageThumbnailEncoder>(),
            options.ThumbnailCacheDir));
        builder.Services.AddSingleton<IThumbnailService>(sp => sp.GetRequiredService<ServerThumbnailService>());
        builder.Services.AddSingleton(sp => new VideoTranscodeService(
            sp.GetRequiredService<IVideoMediaProcessor>(),
            options.ThumbnailCacheDir,
            options.TranscodeCacheMaxBytes));

        builder.Services.AddSingleton<IAndroidFtpSessionFactory, FtpAndroidSessionFactory>();
        builder.Services.AddSingleton<IAndroidBackupConfigStore, ServerInMemoryAndroidConfigStore>();
        builder.Services.AddSingleton<IVaultBridge, WindowsVaultBridge>();
        builder.Services.AddSingleton<IArchiveProtectionGuard, ServerVaultProtectionGuard>();
        builder.Services.AddSingleton<IDeletedPhotoDecisionPolicy, ServerDefaultDeletedPhotoPolicy>();
        builder.Services.AddSingleton<IUpdateWorkGate, ServerNoOpUpdateWorkGate>();
        builder.Services.AddSingleton<IStringLocalizer, ServerPassthroughLocalizer>();
        builder.Services.AddSingleton<AndroidBackupOrchestrator>();
        builder.Services.AddSingleton<IGooglePhotosEngine, GooglePhotosEngineAdapter>();
        builder.Services.AddSingleton<GooglePhotosScopeService>();
        builder.Services.AddSingleton<GooglePhotosCredentialStore>();
        builder.Services.AddSingleton<IGoogleBrowserEnvironment, DefaultGoogleBrowserEnvironment>();
        builder.Services.AddSingleton<IGoogleBrowserTokenCapturer, WindowsWebView2TokenCapturer>();
        builder.Services.AddSingleton<GoogleBrowserLoginService>();
        builder.Services.AddSingleton<IIPhoneDeviceProber, CoreIPhoneDeviceProber>();
        builder.Services.AddSingleton<IAndroidLanDiscoverer, LanAndroidFtpDiscoverer>();
        builder.Services.AddSingleton<IIPhoneBackupRunner, CoreIPhoneBackupRunner>();
        builder.Services.AddSingleton<IIPhoneSyncRunner, CoreIPhoneSyncRunner>();
        builder.Services.AddSingleton<IAndroidSyncRunner, CoreAndroidSyncRunner>();
        builder.Services.AddSingleton<ServerWirelessLinkService>();
        builder.Services.AddSingleton<IRemoteMoreRuntime, CoreRemoteMoreRuntime>();
        builder.Services.AddSingleton<ServerRemoteService>();
        builder.Services.AddHostedService<ServerRemoteHostedService>();
        builder.Services.AddSingleton<IModuleNetworkEgressProvider, NotImplementedModuleNetworkEgressProvider>();
        builder.Services.AddSingleton(sp =>
        {
            ModuleTrustKeyRing keyRing = !string.IsNullOrWhiteSpace(options.ModuleAdditionalTrustedKeysPath)
                ? ModuleTrustKeyRing.LoadWithAdditionalKeysFile(options.ModuleAdditionalTrustedKeysPath)
                : ModuleTrustKeyRing.OfficialDefault;
            return new ModuleSignatureVerifier(keyRing);
        });
        builder.Services.AddSingleton(sp => new ModuleManager(
            new ModuleManagerOptions
            {
                ModulesRootDirectory = options.ResolveModulesDir(),
                HostVersion = typeof(PicHarborServerApp).Assembly.GetName().Version?.ToString() ?? "2.8.0"
            },
            sp.GetRequiredService<ModuleSignatureVerifier>(),
            egressProvider: sp.GetRequiredService<IModuleNetworkEgressProvider>()));
        builder.Services.AddHostedService<ModuleHostHostedService>();
        builder.Services.AddSingleton<TaskProgressHub>();
        builder.Services.AddSingleton<ServerTaskManager>();

        configureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();

        app.UseWebSockets();
        app.UseMiddleware<AuthMiddleware>();

        string? wwwrootDir = EmbeddedBundleExtractor.WwwRootDir;
        if (string.IsNullOrWhiteSpace(wwwrootDir) || !Directory.Exists(wwwrootDir))
        {
            wwwrootDir = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        }

        if (Directory.Exists(wwwrootDir))
        {
            var wwwrootProvider = new PhysicalFileProvider(wwwrootDir);
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = wwwrootProvider
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = wwwrootProvider,
                OnPrepareResponse = ctx =>
                {
                    ctx.Context.Response.Headers.CacheControl = "no-cache";
                }
            });
        }

        string? galleryAssetsDir = EmbeddedBundleExtractor.GalleryAssetsDir;
        if (string.IsNullOrWhiteSpace(galleryAssetsDir) || !Directory.Exists(galleryAssetsDir))
        {
            galleryAssetsDir = Path.Combine(AppContext.BaseDirectory, "WebAssets", "gallery");
        }

        if (Directory.Exists(galleryAssetsDir))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(galleryAssetsDir),
                RequestPath = "/gallery-assets",
                OnPrepareResponse = ctx =>
                {
                    ctx.Context.Response.Headers.CacheControl = "no-cache";
                }
            });
        }

        app.MapAuthEndpoints();
        app.MapWizardEndpoints();
        app.MapSettingsEndpoints();
        app.MapDeviceEndpoints();
        app.MapDeviceIdentityEndpoints();
        app.MapGooglePhotosEndpoints();
        app.MapSyncPreflightEndpoints();
        app.MapLibraryEndpoints();
        app.MapMediaEndpoints();
        app.MapTaskEndpoints();
        app.MapWirelessEndpoints();
        app.MapToolsEndpoints();
        app.MapFsEndpoints();
        app.MapVaultEndpoints();
        app.MapServerFeaturesEndpoints();
        app.MapRemoteMoreEndpoints();
        app.MapModuleEndpoints();
        app.MapWebSocketEndpoints();

        string indexHtmlPath = Path.Combine(wwwrootDir, "index.html");
        if (File.Exists(indexHtmlPath))
        {
            app.MapFallback(async context =>
            {
                if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                    || context.Request.Path.StartsWithSegments("/gallery-assets", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                context.Response.Headers.CacheControl = "no-cache";
                var fi = new FileInfo(indexHtmlPath);
                if (fi.Exists)
                {
                    string etag = $"\"{fi.LastWriteTimeUtc.Ticks:x}-{fi.Length:x}\"";
                    context.Response.Headers.ETag = etag;
                    string ifNoneMatch = context.Request.Headers.IfNoneMatch.ToString();
                    if (!string.IsNullOrWhiteSpace(ifNoneMatch)
                        && (string.Equals(ifNoneMatch.Trim(), "*", StringComparison.Ordinal)
                            || ifNoneMatch.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Contains(etag, StringComparer.Ordinal)))
                    {
                        context.Response.StatusCode = StatusCodes.Status304NotModified;
                        return;
                    }
                }

                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.SendFileAsync(indexHtmlPath);
            });
        }

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            try
            {
                ServerSettingsStore store = app.Services.GetRequiredService<ServerSettingsStore>();
                if (store.Snapshot().Preferences?.WirelessReceiveEnabled == true)
                {
                    app.Services.GetRequiredService<ServerWirelessLinkService>().Start();
                }
            }
            catch
            {
                // Auto-start wireless receiver is best-effort.
            }
        });

        return app;
    }

    public static void ValidateOptions(ServerOptions options, string? persistedPasswordHash = null)
    {
        bool hasPassword = PasswordHasher.IsValidFormat(options.PasswordHash)
            || PasswordHasher.IsValidFormat(persistedPasswordHash);
        if (options.IsWideBind && !hasPassword)
        {
            throw new InvalidOperationException(
                "Refusing to start in server mode (0.0.0.0 bind) without a valid PicHarbor:PasswordHash configured.");
        }
    }
}
