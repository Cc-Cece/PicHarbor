using Microsoft.Extensions.Logging;

namespace PicHarbor.Server.Storage;

public enum SafePathFailureReason
{
    None = 0,
    InvalidOrTraversal = 1,
    AccessDenied = 2
}

/// <summary>
/// Restricts relative path resolution strictly inside a registered library root directory,
/// rejecting <c>..</c> escapes (including percent-encoded forms), rooted/drive-qualified paths,
/// and symlinks resolving outside the root.
/// </summary>
public static class SafePathGuard
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static bool TryResolveInsideRoot(string rootDirectory, string? relativePath, out string resolvedPath) =>
        TryResolveInsideRoot(rootDirectory, relativePath, out resolvedPath, out _, logger: null);

    public static bool TryResolveInsideRoot(
        string rootDirectory,
        string? relativePath,
        out string resolvedPath,
        out SafePathFailureReason failureReason,
        ILogger? logger = null)
    {
        resolvedPath = "";
        failureReason = SafePathFailureReason.InvalidOrTraversal;
        if (string.IsNullOrWhiteSpace(rootDirectory) || string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (relativePath.Contains('\0'))
        {
            return false;
        }

        string candidate = relativePath;
        // Guard against single or double URL-encoded traversal sequences (e.g. %2e%2e, %2f, %5c).
        for (int pass = 0; pass < 2; pass++)
        {
            if (!ValidateRelativeInput(candidate))
            {
                return false;
            }

            string decoded = Uri.UnescapeDataString(candidate);
            if (string.Equals(decoded, candidate, StringComparison.Ordinal))
            {
                break;
            }

            candidate = decoded;
        }

        if (!ValidateRelativeInput(candidate))
        {
            return false;
        }

        string normalizedRoot = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;

        string normalizedRelative = candidate
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        string fullCandidate = Path.GetFullPath(Path.Combine(normalizedRoot, normalizedRelative));
        if (!IsInsideRoot(fullCandidate, normalizedRoot, rootWithSeparator))
        {
            return false;
        }

        if (!ValidateSymlinkContainment(fullCandidate, normalizedRoot, rootWithSeparator, out failureReason, logger))
        {
            return false;
        }

        resolvedPath = fullCandidate;
        failureReason = SafePathFailureReason.None;
        return true;
    }

    private static bool ValidateRelativeInput(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Contains('\0'))
        {
            return false;
        }

        if (Path.IsPathRooted(input) || input.StartsWith('/') || input.StartsWith('\\'))
        {
            return false;
        }

        // Reject Windows drive-letter prefixes (e.g. "C:foo" or "C:/foo") on all platforms.
        if (input.Length >= 2 && char.IsLetter(input[0]) && input[1] == ':')
        {
            return false;
        }

        string[] segments = input.Split(['/', '\\'], StringSplitOptions.None);
        foreach (string segment in segments)
        {
            if (segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInsideRoot(string fullPath, string normalizedRoot, string rootWithSeparator) =>
        fullPath.StartsWith(rootWithSeparator, PathComparison)
        && !string.Equals(fullPath, normalizedRoot, PathComparison);

    private static bool ValidateSymlinkContainment(
        string fullCandidate,
        string normalizedRoot,
        string rootWithSeparator,
        out SafePathFailureReason failureReason,
        ILogger? logger)
    {
        failureReason = SafePathFailureReason.InvalidOrTraversal;

        try
        {
            // Resolve the root itself in case the temp/library directory sits under a symlinked mount (e.g. /var -> /private/var on macOS).
            string effectiveRoot = ResolveRealDirectory(normalizedRoot);
            string effectiveRootWithSep = effectiveRoot + Path.DirectorySeparatorChar;

            if (File.Exists(fullCandidate))
            {
                FileSystemInfo? target = File.ResolveLinkTarget(fullCandidate, returnFinalTarget: true);
                if (target is not null)
                {
                    string realFile = Path.GetFullPath(target.FullName);
                    if (!IsInsideRoot(realFile, effectiveRoot, effectiveRootWithSep)
                        && !IsInsideRoot(realFile, normalizedRoot, rootWithSeparator))
                    {
                        return false;
                    }
                }
            }

            // Walk existing parent directories up to the root to catch symlinked intermediate folders.
            string? dir = Path.GetDirectoryName(fullCandidate);
            while (!string.IsNullOrEmpty(dir) && dir.Length > normalizedRoot.Length)
            {
                if (Directory.Exists(dir))
                {
                    FileSystemInfo? dirTarget = Directory.ResolveLinkTarget(dir, returnFinalTarget: true);
                    if (dirTarget is not null)
                    {
                        string realDir = Path.GetFullPath(dirTarget.FullName);
                        if (!IsInsideRoot(realDir, effectiveRoot, effectiveRootWithSep)
                            && !IsInsideRoot(realDir, normalizedRoot, rootWithSeparator))
                        {
                            return false;
                        }
                    }
                }

                dir = Path.GetDirectoryName(dir);
            }

            failureReason = SafePathFailureReason.None;
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            failureReason = SafePathFailureReason.AccessDenied;
            logger?.LogWarning(ex, "Rejected path '{Path}' because link target resolution was denied.", fullCandidate);
            return false;
        }
        catch (IOException ex)
        {
            failureReason = (ex.HResult & 0xFFFF) == 5
                ? SafePathFailureReason.AccessDenied
                : SafePathFailureReason.InvalidOrTraversal;
            logger?.LogWarning(ex, "Rejected path '{Path}' because link target resolution failed with I/O error.", fullCandidate);
            return false;
        }
    }

    private static string ResolveRealDirectory(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return dir;
        }

        FileSystemInfo? target = Directory.ResolveLinkTarget(dir, returnFinalTarget: true);
        return (target is not null ? Path.GetFullPath(target.FullName) : dir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
