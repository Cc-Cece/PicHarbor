using System.Diagnostics;
using PicHarbor.Server.Auth;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Endpoints;

public static class FsEndpoints
{
    public static void MapFsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/fs/browse", (
            string? path,
            HttpContext httpContext,
            ServerOptions options,
            ISetupOriginChecker originChecker) =>
        {
            if (options.IsWideBind || !originChecker.IsLoopback(httpContext))
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "LOCAL_ONLY", "Filesystem browsing is only available in local mode.");
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                var roots = new List<object>();
                if (OperatingSystem.IsWindows())
                {
                    foreach (DriveInfo drive in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!drive.IsReady) continue;
                            string label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                                ? drive.Name.TrimEnd('\\')
                                : $"{drive.Name.TrimEnd('\\')} ({drive.VolumeLabel})";
                            roots.Add(new { name = label, path = drive.RootDirectory.FullName });
                        }
                        catch
                        {
                            // Skip unreadable drives.
                        }
                    }
                }
                else
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrWhiteSpace(home) && Directory.Exists(home))
                    {
                        roots.Add(new { name = Path.GetFileName(home) is { Length: > 0 } n ? $"~ ({n})" : "~", path = home });
                    }
                    if (Directory.Exists("/"))
                    {
                        roots.Add(new { name = "/", path = "/" });
                    }
                }

                return Results.Ok(new
                {
                    path = "",
                    parent = (string?)null,
                    directories = roots
                });
            }

            string trimmed = path.Trim();
            if (!Path.IsPathFullyQualified(trimmed))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Path must be absolute.");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(trimmed);
            }
            catch
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid path.");
            }

            if (!Directory.Exists(fullPath))
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "PATH_NOT_FOUND", "Directory does not exist.");
            }

            string? parent = Directory.GetParent(fullPath)?.FullName;
            var directories = new List<object>();
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(fullPath).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name)) continue;
                    directories.Add(new { name, path = dir });
                }
            }
            catch (UnauthorizedAccessException)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ACCESS_DENIED", "Access denied.");
            }
            catch (IOException ex)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "IO_ERROR", ex.Message);
            }

            return Results.Ok(new
            {
                path = fullPath,
                parent,
                directories
            });
        });

        app.MapPost("/api/fs/reveal", (
            RevealPathRequest? body,
            HttpContext httpContext,
            ServerOptions options,
            ISetupOriginChecker originChecker) =>
        {
            if (options.IsWideBind || !originChecker.IsLoopback(httpContext))
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "LOCAL_ONLY", "Reveal in file manager is only available in local mode.");
            }

            if (body is null || string.IsNullOrWhiteSpace(body.Path) || !Path.IsPathFullyQualified(body.Path.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Absolute path is required.");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(body.Path.Trim());
            }
            catch
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Invalid path.");
            }

            bool isFile = File.Exists(fullPath);
            bool isDir = Directory.Exists(fullPath);
            if (!isFile && !isDir)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "PATH_NOT_FOUND", "Target path does not exist.");
            }

            try
            {
                ProcessStartInfo psi;
                if (OperatingSystem.IsWindows())
                {
                    psi = new ProcessStartInfo("explorer.exe")
                    {
                        Arguments = isFile ? $"/select,\"{fullPath}\"" : $"\"{fullPath}\"",
                        UseShellExecute = true
                    };
                }
                else if (OperatingSystem.IsMacOS())
                {
                    psi = new ProcessStartInfo("open") { UseShellExecute = false };
                    if (isFile) psi.ArgumentList.Add("-R");
                    psi.ArgumentList.Add(fullPath);
                }
                else
                {
                    string target = isFile ? (Path.GetDirectoryName(fullPath) ?? fullPath) : fullPath;
                    psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                    psi.ArgumentList.Add(target);
                }

                Process.Start(psi);
                return Results.Ok(new { revealed = true, path = fullPath });
            }
            catch (Exception ex)
            {
                return ApiError.Result(StatusCodes.Status500InternalServerError, "REVEAL_FAILED", ex.Message);
            }
        });
    }

    public sealed record RevealPathRequest(string? Path);
}
