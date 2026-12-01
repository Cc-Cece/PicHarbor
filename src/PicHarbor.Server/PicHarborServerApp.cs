using Microsoft.Extensions.FileProviders;
using PicHarbor.AppServices.Search;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Endpoints;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;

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

        ValidateOptions(options);

        string[] urls = overrideUrls is { Length: > 0 }
            ? overrideUrls
            : [$"http://{options.ResolveBindHost()}:{options.Port}"];
        builder.WebHost.UseUrls(urls);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new SessionStore(TimeSpan.FromHours(options.SessionTtlHours)));
        builder.Services.AddSingleton(new LibraryRootRegistry(options.Libraries));
        builder.Services.AddSingleton<ISearchCatalogReader, ArchiveSearchCatalogReader>();
        builder.Services.AddSingleton<IHeicDecoder, CliHeicDecoder>();
        builder.Services.AddSingleton<IImageThumbnailEncoder, StbThumbnailEncoder>();
        builder.Services.AddSingleton(sp => new ServerThumbnailService(
            sp.GetRequiredService<IImageThumbnailEncoder>(),
            options.ThumbnailCacheDir));
        builder.Services.AddSingleton<IThumbnailService>(sp => sp.GetRequiredService<ServerThumbnailService>());
        configureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();

        app.UseMiddleware<AuthMiddleware>();

        string galleryAssetsDir = Path.Combine(AppContext.BaseDirectory, "WebAssets", "gallery");
        if (Directory.Exists(galleryAssetsDir))
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(galleryAssetsDir),
                RequestPath = "/gallery-assets"
            });
        }

        app.MapAuthEndpoints();
        app.MapLibraryEndpoints();
        app.MapMediaEndpoints();

        return app;
    }

    public static void ValidateOptions(ServerOptions options)
    {
        if (options.IsWideBind && !PasswordHasher.IsValidFormat(options.PasswordHash))
        {
            throw new InvalidOperationException(
                "Refusing to start in server mode (0.0.0.0 bind) without a valid PicHarbor:PasswordHash configured.");
        }
    }
}
