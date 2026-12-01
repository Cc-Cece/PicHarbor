using System.Reflection;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public sealed record SetPrimaryRootRequest(string? RootId);

public sealed record AddStorageRootRequest(string? Path, string? Name = null);

public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings", (LibraryRootRegistry registry, ServerOptions options) =>
        {
            registry.Refresh();
            return Results.Ok(BuildSettingsPayload(registry, options));
        });

        endpoints.MapPost("/api/settings/primary-root", (
            SetPrimaryRootRequest? body,
            LibraryRootRegistry registry,
            ServerOptions options) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.RootId))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "rootId is required.");
            }

            if (!registry.TrySetPrimaryRoot(body.RootId.Trim()))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "ROOT_NOT_FOUND", $"Storage root '{body.RootId}' not found.");
            }

            return Results.Ok(BuildSettingsPayload(registry, options));
        });

        endpoints.MapPost("/api/settings/roots", (
            AddStorageRootRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "An absolute storage root path is required.");
            }

            string rawPath = body.Path.Trim();
            if (!Path.IsPathFullyQualified(rawPath))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_ROOT_PATH", "Storage root path must be fully qualified.");
            }

            LibraryRoot added = registry.AddUserRoot(rawPath, body.Name);
            return Results.Created($"/api/settings/roots/{added.Id}", ToRootDto(added));
        });

        endpoints.MapDelete("/api/settings/roots/{id}", (string id, LibraryRootRegistry registry) =>
        {
            (bool removed, string? errorCode) = registry.RemoveUserRoot(id);
            if (!removed)
            {
                int status = errorCode == "CANNOT_REMOVE_BUILTIN_ROOT"
                    ? StatusCodes.Status409Conflict
                    : StatusCodes.Status404NotFound;
                return ApiError.Result(status, errorCode ?? "ROOT_NOT_FOUND", "Could not remove storage root.");
            }

            return Results.Ok(new { removed = true, id });
        });

        return endpoints;
    }

    private static object BuildSettingsPayload(LibraryRootRegistry registry, ServerOptions options)
    {
        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        return new
        {
            primaryRootId = registry.PrimaryRootId,
            bindMode = options.BindMode,
            port = options.Port,
            version,
            roots = registry.All.Select(ToRootDto).ToList()
        };
    }

    internal static object ToRootDto(LibraryRoot r) => new
    {
        id = r.Id,
        name = r.Name,
        rootPath = r.RootPath,
        storageRootPath = r.StorageRootPath,
        driveLetter = r.DriveLetter,
        totalBytes = r.TotalBytes,
        availableFreeBytes = r.AvailableFreeBytes,
        hasArchive = r.HasArchive,
        isPrimary = r.IsPrimary,
        isSystemDrive = r.IsSystemDrive,
        isUserAdded = r.IsUserAdded
    };
}
