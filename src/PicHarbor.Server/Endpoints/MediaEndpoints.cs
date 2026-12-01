using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using PicHarbor.Server.Media;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public static class MediaEndpoints
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = CreateContentTypeProvider();

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/libraries/{libraryId}/thumbnails/{*relativePath}", async (
            string libraryId,
            string? relativePath,
            string? size,
            LibraryRootRegistry registry,
            ServerThumbnailService thumbnails,
            HttpContext context,
            CancellationToken ct) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (!ThumbnailPreset.TryResolve(size, out int maxDimension))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_THUMBNAIL_SIZE", "Supported thumbnail sizes are: sm, md, lg, xl.");
            }

            if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, relativePath, out string resolvedPath))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Invalid or out-of-root thumbnail path.");
            }

            if (!File.Exists(resolvedPath))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ITEM_NOT_FOUND", "Media file not found.");
            }

            CachedThumbnail cached;
            try
            {
                cached = await thumbnails.GetOrCreateAsync(resolvedPath, maxDimension, ct);
            }
            catch (UnsupportedMediaException ex)
            {
                return ApiError.Result(StatusCodes.Status415UnsupportedMediaType, "UNSUPPORTED_MEDIA", ex.Message);
            }

            context.Response.Headers[HeaderNames.CacheControl] = "private, max-age=3600";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";

            return Results.File(
                cached.CacheFilePath,
                contentType: cached.ContentType,
                lastModified: cached.LastModifiedUtc,
                entityTag: new EntityTagHeaderValue(cached.ETag),
                enableRangeProcessing: false);
        });

        endpoints.MapGet("/api/libraries/{libraryId}/stream/{*relativePath}", async (
            string libraryId,
            string? relativePath,
            string? compat,
            LibraryRootRegistry registry,
            VideoTranscodeService transcodeService,
            HttpContext context,
            CancellationToken ct) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (!SafePathGuard.TryResolveInsideRoot(root!.RootPath, relativePath, out string resolvedPath))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Invalid or out-of-root stream path.");
            }

            var info = new FileInfo(resolvedPath);
            if (!info.Exists)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ITEM_NOT_FOUND", "Media file not found.");
            }

            string servePath = resolvedPath;
            string contentType = ResolveContentType(resolvedPath);

            if (string.Equals(compat, "h264", StringComparison.OrdinalIgnoreCase))
            {
                CachedVideo cached = await transcodeService.GetH264CompatAsync(resolvedPath, contentType, ct);
                servePath = cached.FilePath;
                contentType = cached.ContentType;
                info = new FileInfo(servePath);
            }

            (DateTimeOffset lastModifiedUtc, EntityTagHeaderValue entityTag) = ComputeFileValidators(info);

            context.Response.Headers[HeaderNames.CacheControl] = "private, max-age=3600";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";

            return Results.File(
                servePath,
                contentType: contentType,
                lastModified: lastModifiedUtc,
                entityTag: entityTag,
                enableRangeProcessing: true);
        });

        return endpoints;
    }

    internal static string ResolveContentType(string filePath) =>
        ContentTypes.TryGetContentType(filePath, out string? detected)
            ? detected
            : "application/octet-stream";

    internal static (DateTimeOffset LastModifiedUtc, EntityTagHeaderValue EntityTag) ComputeFileValidators(FileInfo info)
    {
        long ticks = info.LastWriteTimeUtc.Ticks - (info.LastWriteTimeUtc.Ticks % TimeSpan.TicksPerSecond);
        var lastModifiedUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
        string raw = $"{info.FullName}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
        return (lastModifiedUtc, new EntityTagHeaderValue($"\"{hash}\""));
    }

    private static FileExtensionContentTypeProvider CreateContentTypeProvider()
    {
        var provider = new FileExtensionContentTypeProvider();
        provider.Mappings[".mov"] = "video/quicktime";
        provider.Mappings[".mp4"] = "video/mp4";
        provider.Mappings[".m4v"] = "video/x-m4v";
        provider.Mappings[".mkv"] = "video/x-matroska";
        provider.Mappings[".webm"] = "video/webm";
        provider.Mappings[".avi"] = "video/x-msvideo";
        provider.Mappings[".3gp"] = "video/3gpp";
        provider.Mappings[".heic"] = "image/heic";
        provider.Mappings[".heif"] = "image/heif";
        provider.Mappings[".webp"] = "image/webp";
        return provider;
    }
}
