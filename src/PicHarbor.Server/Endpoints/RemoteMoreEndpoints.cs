using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicHarbor.Core.Remote;
using PicHarbor.Server.GooglePhotos;

namespace PicHarbor.Server.Endpoints;

public interface IRemoteMoreRuntime
{
    Task<JsonObject> CallAsync(string action, JsonObject? payload = null, CancellationToken ct = default);
}

public sealed class CoreRemoteMoreRuntime : IRemoteMoreRuntime
{
    private readonly RemoteRuntime runtime = new();

    public Task<JsonObject> CallAsync(string action, JsonObject? payload = null, CancellationToken ct = default) =>
        runtime.CallAsync(action, payload, ct);
}

public static class RemoteMoreEndpoints
{
    private const long MaxAttachmentBytes = 5L * 1024 * 1024;
    private const int MaxScreenshots = 3;
    private const int MaxDiagnostics = 1;

    public static void MapRemoteMoreEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/remote/more", async (
            bool? cached,
            IRemoteMoreRuntime runtime,
            CancellationToken ct) =>
        {
            var payload = new JsonObject();
            if (cached == true) payload["cached"] = true;
            JsonObject result = await runtime.CallAsync("more", payload, ct).ConfigureAwait(false);
            return Results.Text(result.ToJsonString(), "application/json");
        });

        app.MapPost("/api/remote/action", async (
            HttpContext httpContext,
            IRemoteMoreRuntime runtime,
            CancellationToken ct) =>
        {
            JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
            string action = body?["action"]?.GetValue<string>()?.Trim() ?? "";
            if (string.IsNullOrEmpty(action))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "action is required.");
            }

            var payload = new JsonObject
            {
                ["action"] = action,
                ["values"] = body?["values"] is JsonObject vals ? vals.DeepClone() : new JsonObject()
            };
            JsonObject result = await runtime.CallAsync("action", payload, ct).ConfigureAwait(false);
            return Results.Text(result.ToJsonString(), "application/json");
        });

        app.MapPost("/api/remote/dialog/prepare", async (
            HttpContext httpContext,
            IRemoteMoreRuntime runtime,
            CancellationToken ct) =>
        {
            JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
            if (body?["dialog"] is not JsonObject dialog)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "dialog object is required.");
            }

            var payload = new JsonObject { ["dialog"] = dialog.DeepClone() };
            JsonObject result = await runtime.CallAsync("dialog_prepare", payload, ct).ConfigureAwait(false);
            return Results.Text(result.ToJsonString(), "application/json");
        });

        app.MapPost("/api/remote/dialog/complete", async (
            HttpContext httpContext,
            IRemoteMoreRuntime runtime,
            CancellationToken ct) =>
        {
            JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
            string button = body?["button"]?.GetValue<string>()?.Trim() ?? "";
            if (body?["dialog"] is not JsonObject dialog || string.IsNullOrEmpty(button))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "dialog and button are required.");
            }

            var payload = new JsonObject
            {
                ["dialog"] = dialog.DeepClone(),
                ["button"] = button
            };
            JsonObject result = await runtime.CallAsync("dialog_complete", payload, ct).ConfigureAwait(false);
            return Results.Text(result.ToJsonString(), "application/json");
        });

        app.MapPost("/api/remote/feedback", async (
            HttpContext httpContext,
            IRemoteMoreRuntime runtime,
            GooglePhotosCredentialStore credentialStore,
            CancellationToken ct) =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "picharbor-feedback-" + Guid.NewGuid().ToString("N"));
            try
            {
                JsonObject values;
                var filesArray = new JsonArray();

                if (httpContext.Request.HasFormContentType)
                {
                    IFormCollection form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
                    string? rawValues = form["values"].FirstOrDefault();
                    values = !string.IsNullOrWhiteSpace(rawValues) && JsonNode.Parse(rawValues) is JsonObject parsed
                        ? parsed
                        : new JsonObject();

                    int screenshots = 0;
                    int diagnostics = 0;
                    Directory.CreateDirectory(tempDir);

                    foreach (IFormFile file in form.Files)
                    {
                        if (file.Length <= 0 || file.Length > MaxAttachmentBytes)
                        {
                            return ApiError.Result(StatusCodes.Status400BadRequest, "ATTACHMENT_TOO_LARGE", "Each attachment must be between 1 byte and 5 MB.");
                        }

                        bool isDiag = string.Equals(file.Name, "diagnostic", StringComparison.OrdinalIgnoreCase)
                            || file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

                        if (isDiag)
                        {
                            if (++diagnostics > MaxDiagnostics)
                            {
                                return ApiError.Result(StatusCodes.Status400BadRequest, "TOO_MANY_ATTACHMENTS", "At most 1 diagnostic zip is allowed.");
                            }
                        }
                        else
                        {
                            if (++screenshots > MaxScreenshots)
                            {
                                return ApiError.Result(StatusCodes.Status400BadRequest, "TOO_MANY_ATTACHMENTS", "At most 3 screenshots are allowed.");
                            }
                        }

                        string safeExt = isDiag ? ".zip" : ".jpg";
                        string savedPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}{safeExt}");
                        await using (FileStream fs = File.Create(savedPath))
                        {
                            await file.CopyToAsync(fs, ct).ConfigureAwait(false);
                        }

                        filesArray.Add(new JsonObject
                        {
                            ["kind"] = isDiag ? "diagnostic" : "screenshot",
                            ["path"] = savedPath,
                            ["name"] = string.IsNullOrWhiteSpace(file.FileName) ? Path.GetFileName(savedPath) : file.FileName,
                            ["mime"] = isDiag ? "application/zip" : "image/jpeg"
                        });
                    }
                }
                else
                {
                    JsonObject? body = await ReadJsonObjectAsync(httpContext, ct).ConfigureAwait(false);
                    values = body?["values"] is JsonObject vals ? vals.DeepClone().AsObject() : new JsonObject();
                }

                // Server generates email and account_ref matching WPF RemoteMoreControl.cs
                string email = credentialStore.GetSnapshot().Email?.Trim() ?? "";
                values["email"] = email;
                values["account_ref"] = string.IsNullOrEmpty(email)
                    ? ""
                    : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RemoteRuntime.Home + email)));

                var payload = new JsonObject
                {
                    ["values"] = values,
                    ["files"] = filesArray
                };
                JsonObject result = await runtime.CallAsync("feedback", payload, ct).ConfigureAwait(false);
                return Results.Text(result.ToJsonString(), "application/json");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });
    }

    private static async Task<JsonObject?> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct)
    {
        try
        {
            JsonNode? node = await JsonNode.ParseAsync(ctx.Request.Body, cancellationToken: ct).ConfigureAwait(false);
            return node as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
