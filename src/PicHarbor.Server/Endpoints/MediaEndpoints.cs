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
            ILoggerFactory loggerFactory,
            HttpContext context,
            CancellationToken ct) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            if (!ThumbnailPreset.TryResolve(size, out int maxDimension))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_THUMBNAIL_SIZE", "Supported thumbnail sizes are: sm, md, lg, xl.");
            }

            ILogger logger = loggerFactory.CreateLogger("PicHarbor.Server.MediaEndpoints");
            if (!SafePathGuard.TryResolveInsideRoot(root.RootPath, relativePath, out string resolvedPath, out SafePathFailureReason failureReason, logger))
            {
                if (failureReason == SafePathFailureReason.AccessDenied)
                {
                    return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested media path was denied.");
                }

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
            catch (UnauthorizedAccessException ex)
            {
                logger.LogWarning(ex, "Thumbnail generation denied for '{Path}'.", resolvedPath);
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested media file was denied.");
            }
            catch (UnsupportedMediaException ex)
            {
                // Browsers render WebP natively: if ffmpeg is unavailable to resize, serve the original WebP directly instead of 415.
                if (string.Equals(Path.GetExtension(resolvedPath), ".webp", StringComparison.OrdinalIgnoreCase))
                {
                    var webpInfo = new FileInfo(resolvedPath);
                    (DateTimeOffset lastMod, EntityTagHeaderValue etag) = ComputeFileValidators(webpInfo);
                    context.Response.Headers[HeaderNames.CacheControl] = "private, max-age=86400, immutable";
                    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                    return Results.File(
                        resolvedPath,
                        contentType: "image/webp",
                        lastModified: lastMod,
                        entityTag: etag,
                        enableRangeProcessing: false);
                }

                string code = ex.ErrorCode ?? "UNSUPPORTED_MEDIA";
                context.Response.Headers["X-PicHarbor-Error-Code"] = code;
                return ApiError.Result(StatusCodes.Status415UnsupportedMediaType, code, ex.Message);
            }

            context.Response.Headers[HeaderNames.CacheControl] = "private, max-age=86400, immutable";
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
            ILoggerFactory loggerFactory,
            HttpContext context,
            CancellationToken ct) =>
        {
            if (!registry.TryGet(libraryId, out LibraryRoot? root))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", $"Library '{libraryId}' not found.");
            }

            if (root!.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive directory is inaccessible (it may be locked by PicHarbor Vault).");
            }

            ILogger logger = loggerFactory.CreateLogger("PicHarbor.Server.MediaEndpoints");
            if (!SafePathGuard.TryResolveInsideRoot(root.RootPath, relativePath, out string resolvedPath, out SafePathFailureReason failureReason, logger))
            {
                if (failureReason == SafePathFailureReason.AccessDenied)
                {
                    return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested media path was denied.");
                }

                return ApiError.Result(StatusCodes.Status400BadRequest, "PATH_TRAVERSAL_REJECTED", "Invalid or out-of-root stream path.");
            }

            var info = new FileInfo(resolvedPath);
            if (!info.Exists)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ITEM_NOT_FOUND", "Media file not found.");
            }

            string servePath = resolvedPath;
            string contentType = ResolveContentType(resolvedPath);

            try
            {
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
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogWarning(ex, "Stream access denied for '{Path}'.", resolvedPath);
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Access to the requested media file was denied.");
            }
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
