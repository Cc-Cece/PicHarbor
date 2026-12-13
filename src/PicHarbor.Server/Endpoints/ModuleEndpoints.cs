using System.Text.Json;
using System.Text.Json.Nodes;
using PicHarbor.AppServices.Modules;

namespace PicHarbor.Server.Endpoints;

/// <summary>
/// REST endpoints for managing PicHarbor modules (list, install, enable, disable, uninstall,
/// settings schema &amp; persistence, commands, health checks, logs, and local blacklist inspection).
/// </summary>
public static class ModuleEndpoints
{
    private const long MaxUploadZipBytes = 32L * 1024 * 1024;

    public static void MapModuleEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/modules");

        group.MapGet("", (ModuleManager manager) =>
        {
            return Results.Ok(new
            {
                hostApiVersion = ModuleConstants.HostApiVersion,
                protocolVersion = ModuleConstants.ProtocolVersion,
                supportedExecutionLayers = ModuleExecutionLayers.SupportedV1.ToArray(),
                modules = manager.ListModules()
            });
        });

        group.MapGet("/blacklist", (ModuleManager manager) =>
        {
            return Results.Ok(new
            {
                entries = manager.Blacklist.List()
            });
        });

        group.MapGet("/{id}", (string id, ModuleManager manager) =>
        {
            ModuleInfoSnapshot? snapshot = manager.GetModule(id);
            return snapshot is null
                ? ApiError.Result(StatusCodes.Status404NotFound, ModuleErrorCodes.ModuleNotFound, $"Module '{id}' not found.")
                : Results.Ok(snapshot);
        });

        group.MapPost("/install", async (HttpContext httpContext, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                ModuleInfoSnapshot installed;
                if (httpContext.Request.HasFormContentType)
                {
                    IFormCollection form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
                    IFormFile? file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                    bool overwrite = bool.TryParse(form["overwrite"].FirstOrDefault(), out bool ov) && ov;
                    if (file is null || file.Length <= 0)
                    {
                        return ApiError.Result(StatusCodes.Status400BadRequest, ModuleErrorCodes.ArchiveInvalid, "A module .zip file is required.");
                    }

                    if (file.Length > MaxUploadZipBytes)
                    {
                        return ApiError.Result(StatusCodes.Status400BadRequest, ModuleErrorCodes.ArchiveInvalid, $"Uploaded module archive exceeds {MaxUploadZipBytes} bytes.");
                    }

                    await using Stream stream = file.OpenReadStream();
                    installed = await manager.InstallFromZipStreamAsync(stream, overwrite, ct).ConfigureAwait(false);
                }
                else
                {
                    JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
                    string path = body?["path"]?.GetValue<string>()?.Trim() ?? "";
                    bool overwrite = body?["overwrite"]?.GetValue<bool>() ?? false;
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        return ApiError.Result(StatusCodes.Status400BadRequest, ModuleErrorCodes.ArchiveInvalid, "Package path (local directory or .zip) is required.");
                    }

                    installed = await manager.InstallFromPathAsync(path, overwrite, ct).ConfigureAwait(false);
                }

                return Results.Ok(new { module = installed });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapPost("/{id}/enable", async (string id, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                ModuleInfoSnapshot snapshot = await manager.EnableAsync(id, ct).ConfigureAwait(false);
                return Results.Ok(new { module = snapshot });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapPost("/{id}/disable", async (string id, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                ModuleInfoSnapshot snapshot = await manager.DisableAsync(id, ct).ConfigureAwait(false);
                return Results.Ok(new { module = snapshot });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapDelete("/{id}", async (string id, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                await manager.UninstallAsync(id, ct).ConfigureAwait(false);
                return Results.Ok(new { ok = true, id });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapGet("/{id}/settings", (string id, ModuleManager manager) =>
        {
            ModuleInfoSnapshot? snapshot = manager.GetModule(id);
            if (snapshot is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, ModuleErrorCodes.ModuleNotFound, $"Module '{id}' not found.");
            }

            return Results.Ok(new
            {
                id = snapshot.Id,
                schema = snapshot.SettingsSchema,
                values = snapshot.Settings
            });
        });

        group.MapPut("/{id}/settings", async (string id, HttpContext httpContext, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
                JsonObject? patch = body?["values"] as JsonObject ?? body;
                if (patch is null)
                {
                    return ApiError.Result(StatusCodes.Status400BadRequest, ModuleErrorCodes.SettingsInvalid, "Settings object payload is required.");
                }

                JsonObject updated = await manager.UpdateSettingsAsync(id, patch, ct).ConfigureAwait(false);
                ModuleInfoSnapshot? snapshot = manager.GetModule(id);
                return Results.Ok(new
                {
                    id,
                    values = updated,
                    module = snapshot
                });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapPost("/{id}/commands/{commandId}", async (string id, string commandId, HttpContext httpContext, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
                JsonObject? args = body?["arguments"] as JsonObject ?? body ?? new JsonObject();
                JsonNode? result = await manager.InvokeCommandAsync(id, commandId, args, ct).ConfigureAwait(false);
                return Results.Ok(new
                {
                    ok = true,
                    id,
                    commandId,
                    result
                });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapPost("/{id}/health", async (string id, ModuleManager manager, CancellationToken ct) =>
        {
            try
            {
                ModuleReportedStatus status = await manager.CheckHealthAsync(id, ct).ConfigureAwait(false);
                return Results.Ok(new { id, status });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });

        group.MapGet("/{id}/logs", (string id, int? limit, ModuleManager manager) =>
        {
            try
            {
                IReadOnlyList<ModuleLogEntry> logs = manager.GetLogs(id, limit);
                return Results.Ok(new { id, logs });
            }
            catch (ModuleFrameworkException ex)
            {
                return MapModuleError(ex);
            }
        });
    }

    private static IResult MapModuleError(ModuleFrameworkException ex)
    {
        int statusCode = ex.ErrorCode switch
        {
            ModuleErrorCodes.ModuleNotFound => StatusCodes.Status404NotFound,
            ModuleErrorCodes.ModuleAlreadyInstalled => StatusCodes.Status409Conflict,
            ModuleErrorCodes.ModuleNotRunning => StatusCodes.Status409Conflict,
            ModuleErrorCodes.SignatureMissing
                or ModuleErrorCodes.SignatureKey
                or ModuleErrorCodes.SignatureFormat
                or ModuleErrorCodes.SignatureInvalid
                or ModuleErrorCodes.SignaturePayloadMismatch
                or ModuleErrorCodes.PackageIntegrityFailed
                or ModuleErrorCodes.ThirdPartyNotSupported
                or ModuleErrorCodes.ModuleBlacklisted
                or ModuleErrorCodes.CapabilityDenied => StatusCodes.Status403Forbidden,
            ModuleErrorCodes.ManifestMissing
                or ModuleErrorCodes.ManifestInvalid
                or ModuleErrorCodes.IncompatibleHostApi
                or ModuleErrorCodes.UnsupportedExecutionLayer
                or ModuleErrorCodes.SettingsInvalid
                or ModuleErrorCodes.ArchiveInvalid => StatusCodes.Status400BadRequest,
            ModuleErrorCodes.CapabilityNotImplemented => StatusCodes.Status501NotImplemented,
            _ => StatusCodes.Status500InternalServerError
        };

        return ApiError.Result(statusCode, ex.ErrorCode, ex.Message);
    }

    private static async Task<JsonObject?> ReadJsonObjectAsync(HttpContext httpContext, CancellationToken ct)
    {
        if (httpContext.Request.ContentLength == 0)
        {
            return null;
        }

        try
        {
            JsonNode? node = await JsonNode.ParseAsync(httpContext.Request.Body, cancellationToken: ct).ConfigureAwait(false);
            return node as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
