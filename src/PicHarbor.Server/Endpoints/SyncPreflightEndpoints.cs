using PicHarbor.Server.Storage;

namespace PicHarbor.Server.Endpoints;

public static class SyncPreflightEndpoints
{
    private static readonly HashSet<string> StillExts = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".jpg", ".jpeg" };
    private static readonly HashSet<string> RawExts = new(StringComparer.OrdinalIgnoreCase) { ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".orf", ".rw2" };

    public static void MapSyncPreflightEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/sync/preflight", (
            SyncPreflightRequest? body,
            LibraryRootRegistry registry) =>
        {
            if (body is null)
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Request body is required.");
            }

            LibraryRoot? root = !string.IsNullOrWhiteSpace(body.LibraryId) && registry.TryGet(body.LibraryId, out LibraryRoot? found)
                ? found
                : registry.GetPrimaryRoot();

            if (root is null)
            {
                return ApiError.Result(StatusCodes.Status404NotFound, "LIBRARY_NOT_FOUND", "Target library not found.");
            }
            if (root.IsInaccessible)
            {
                return ApiError.Result(StatusCodes.Status403Forbidden, "ARCHIVE_INACCESSIBLE", "Archive is inaccessible.");
            }

            if (!string.Equals(body.ScopeMode, "manual", StringComparison.OrdinalIgnoreCase)
                || body.TargetRelativePaths is not { Length: > 0 })
            {
                return Results.Ok(new
                {
                    hasIssues = false,
                    missingLivePairsCount = 0,
                    missingSidecarsCount = 0,
                    missingRawPairsCount = 0,
                    missingPaths = Array.Empty<string>()
                });
            }

            var selected = new HashSet<string>(
                body.TargetRelativePaths.Select(p => p.Replace('\\', '/').TrimStart('/')),
                StringComparer.OrdinalIgnoreCase);

            var missingPaths = new List<string>();
            var missingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int missingLive = 0;
            int missingSidecar = 0;
            int missingRaw = 0;

            foreach (string rel in selected)
            {
                string full = Path.Combine(root.RootPath, rel.Replace('/', Path.DirectorySeparatorChar));
                string? dir = Path.GetDirectoryName(full);
                string stem = Path.GetFileNameWithoutExtension(full);
                string ext = Path.GetExtension(full);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(stem) || !Directory.Exists(dir)) continue;

                try
                {
                    foreach (string sibling in Directory.EnumerateFiles(dir, stem + ".*"))
                    {
                        string sibRel = Path.GetRelativePath(root.RootPath, sibling).Replace('\\', '/');
                        if (selected.Contains(sibRel) || !missingSet.Add(sibRel)) continue;

                        string sibExt = Path.GetExtension(sibling);
                        if ((StillExts.Contains(ext) && sibExt.Equals(".mov", StringComparison.OrdinalIgnoreCase))
                            || (ext.Equals(".mov", StringComparison.OrdinalIgnoreCase) && StillExts.Contains(sibExt)))
                        {
                            missingLive++;
                            missingPaths.Add(sibRel);
                        }
                        else if (sibExt.Equals(".aae", StringComparison.OrdinalIgnoreCase))
                        {
                            missingSidecar++;
                            missingPaths.Add(sibRel);
                        }
                        else if ((RawExts.Contains(ext) && StillExts.Contains(sibExt))
                            || (StillExts.Contains(ext) && RawExts.Contains(sibExt)))
                        {
                            missingRaw++;
                            missingPaths.Add(sibRel);
                        }
                    }
                }
                catch
                {
                    // Skip unreadable directory.
                }
            }

            return Results.Ok(new
            {
                hasIssues = missingPaths.Count > 0,
                missingLivePairsCount = missingLive,
                missingSidecarsCount = missingSidecar,
                missingRawPairsCount = missingRaw,
                missingPaths
            });
        });

        app.MapPost("/api/sync/iphone/merge", (MergeIPhoneSyncFolderRequest? body) =>
        {
            if (body is null
                || string.IsNullOrWhiteSpace(body.OldFolder)
                || string.IsNullOrWhiteSpace(body.NewFolder)
                || !Path.IsPathFullyQualified(body.OldFolder.Trim())
                || !Path.IsPathFullyQualified(body.NewFolder.Trim()))
            {
                return ApiError.Result(StatusCodes.Status400BadRequest, "INVALID_REQUEST", "Valid absolute OldFolder and NewFolder are required.");
            }

            string oldDir = Path.GetFullPath(body.OldFolder.Trim());
            string newDir = Path.GetFullPath(body.NewFolder.Trim());
            if (!Directory.Exists(oldDir))
            {
                return Results.Ok(new { moved = 0, skipped = 0, oldFolder = oldDir, newFolder = newDir });
            }

            Directory.CreateDirectory(newDir);
            int moved = 0;
            int skipped = 0;
            foreach (string src in Directory.EnumerateFiles(oldDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(oldDir, src);
                string dst = Path.Combine(newDir, rel);
                string? parent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                if (File.Exists(dst))
                {
                    skipped++;
                }
                else
                {
                    File.Move(src, dst);
                    moved++;
                }
            }

            return Results.Ok(new { moved, skipped, oldFolder = oldDir, newFolder = newDir });
        });
    }

    public sealed record SyncPreflightRequest(
        string? LibraryId,
        string? Target,
        string? ScopeMode,
        string[]? TargetRelativePaths);

    public sealed record MergeIPhoneSyncFolderRequest(string? OldFolder, string? NewFolder);
}
