using System.Runtime.CompilerServices;
using PicHarbor.Core.Errors;

namespace PicHarbor.Core.Device;

/// <summary>
/// Recursively walks the device's <c>/DCIM/</c> (and optionally <c>/PhotoData/CPLAssets/</c>)
/// tree over the read-only <see cref="IPhoneClient"/>, yielding every regular media file it finds.
/// </summary>
public sealed class DcimEnumerator
{
    /// <summary>The conventional AFC root of the camera roll.</summary>
    public const string DefaultRoot = "/DCIM/";

    /// <summary>Read-only AFC root where iOS stores locally cached iCloud Photo Library assets.</summary>
    public const string CplAssetsRoot = "/PhotoData/CPLAssets/";

    /// <summary>Read-only AFC path probed for iTunes/Finder-synced photos.</summary>
    public const string SyncRoot = "/PhotoData/Sync";

    private static readonly HashSet<string> NonMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ithmb", ".sqlite", ".sqlite-wal", ".sqlite-shm", ".plist", ".bplist",
        ".db", ".db-wal", ".db-shm", ".log", ".dat", ".bin", ".index", ".tmp", ".lock",
    };

    private readonly IPhoneClient client;

    /// <summary>Creates an enumerator over the supplied read-only device client.</summary>
    /// <param name="client">A connected read-only device client.</param>
    public DcimEnumerator(IPhoneClient client) => this.client = client;

    /// <summary>
    /// Enumerates all regular files beneath <paramref name="root"/>, descending into subdirectories.
    /// Directories themselves are not yielded.
    /// </summary>
    /// <param name="root">The AFC directory to walk. Defaults to <see cref="DefaultRoot"/>.</param>
    /// <param name="cancellationToken">Token to observe for cancellation.</param>
    /// <returns>An async stream of <see cref="RemoteFile"/> descriptors.</returns>
    public async IAsyncEnumerable<RemoteFile> EnumerateAsync(
        string root = DefaultRoot,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        UsbMediaSource source = NormalizeDirectory(root).StartsWith("/PhotoData/CPLAssets", StringComparison.OrdinalIgnoreCase)
            ? UsbMediaSource.CplAssets
            : UsbMediaSource.Dcim;
        var pending = new Stack<string>();
        pending.Push(NormalizeDirectory(root));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();

            IReadOnlyList<string> names = await client.ListDirectoryAsync(directory, cancellationToken)
                .ConfigureAwait(false);

            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = CombinePath(directory, name);
                RemoteFileInfo info = await client.GetFileInfoAsync(path, cancellationToken)
                    .ConfigureAwait(false);

                if (info.IsDirectory)
                {
                    if (source == UsbMediaSource.CplAssets && IsIgnoredMetadataDirectory(name))
                    {
                        continue;
                    }
                    pending.Push(path);
                }
                else
                {
                    if (source == UsbMediaSource.CplAssets && IsIgnoredMetadataFile(name, info.Size))
                    {
                        continue;
                    }
                    yield return new RemoteFile(path, info.Size, info.ModifiedAt, source);
                }
            }
        }
    }

    /// <summary>
    /// Enumerates <c>/DCIM/</c> first and then (when <paramref name="includeCplAssets"/> is true)
    /// read-only <c>/PhotoData/CPLAssets/</c>, returning both the ordered file list and scan diagnostics.
    /// Ordering <c>/DCIM/</c> before <c>/PhotoData/CPLAssets/</c> ensures original camera-roll files
    /// are processed first for content-hash deduplication.
    /// </summary>
    public async Task<UsbMediaScanResult> EnumerateMediaRootsAsync(
        bool includeCplAssets = true,
        CancellationToken cancellationToken = default)
    {
        var files = new List<RemoteFile>();
        int dcimSubfolders = 0;
        int dcimFiles = 0;
        int cplFiles = 0;
        DateTimeOffset? earliest = null;
        DateTimeOffset? latest = null;

        void TrackTime(DateTimeOffset? modifiedAt)
        {
            if (modifiedAt is null) return;
            if (earliest is null || modifiedAt < earliest) earliest = modifiedAt;
            if (latest is null || modifiedAt > latest) latest = modifiedAt;
        }

        // 1. Walk /DCIM/ first
        var dcimPending = new Stack<string>();
        string dcimRoot = NormalizeDirectory(DefaultRoot);
        dcimPending.Push(dcimRoot);
        while (dcimPending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = dcimPending.Pop();
            IReadOnlyList<string> names;
            try
            {
                names = await client.ListDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
            }
            catch (DeviceException) when (directory != dcimRoot)
            {
                continue;
            }

            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = CombinePath(directory, name);
                RemoteFileInfo info;
                try
                {
                    info = await client.GetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
                }
                catch (DeviceException)
                {
                    continue;
                }

                if (info.IsDirectory)
                {
                    dcimSubfolders++;
                    dcimPending.Push(path);
                }
                else
                {
                    dcimFiles++;
                    TrackTime(info.ModifiedAt);
                    files.Add(new RemoteFile(path, info.Size, info.ModifiedAt, UsbMediaSource.Dcim));
                }
            }
        }

        // 2. Read-only walk /PhotoData/CPLAssets/ for locally downloaded iCloud originals
        if (includeCplAssets)
        {
            string cplRoot = NormalizeDirectory(CplAssetsRoot);
            IReadOnlyList<string>? cplTop = null;
            try
            {
                cplTop = await client.ListDirectoryAsync(cplRoot, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceException or IOException or UnauthorizedAccessException)
            {
                cplTop = null;
            }

            if (cplTop is not null)
            {
                var cplPending = new Stack<(string Dir, IReadOnlyList<string>? Preloaded)>();
                cplPending.Push((cplRoot, cplTop));
                while (cplPending.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (string directory, IReadOnlyList<string>? preloaded) = cplPending.Pop();
                    IReadOnlyList<string> names;
                    if (preloaded is not null)
                    {
                        names = preloaded;
                    }
                    else
                    {
                        try
                        {
                            names = await client.ListDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is DeviceException or IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }
                    }

                    foreach (string name in names)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string path = CombinePath(directory, name);
                        RemoteFileInfo info;
                        try
                        {
                            info = await client.GetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is DeviceException or IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }

                        if (info.IsDirectory)
                        {
                            if (!IsIgnoredMetadataDirectory(name))
                            {
                                cplPending.Push((path, null));
                            }
                        }
                        else if (!IsIgnoredMetadataFile(name, info.Size))
                        {
                            cplFiles++;
                            TrackTime(info.ModifiedAt);
                            files.Add(new RemoteFile(path, info.Size, info.ModifiedAt, UsbMediaSource.CplAssets));
                        }
                    }
                }
            }
        }

        // 3. Read-only probe for /PhotoData/Sync
        bool syncDetected = false;
        try
        {
            RemoteFileInfo syncInfo = await client.GetFileInfoAsync(SyncRoot, cancellationToken).ConfigureAwait(false);
            syncDetected = syncInfo.IsDirectory;
        }
        catch (Exception ex) when (ex is DeviceException or IOException or UnauthorizedAccessException)
        {
            syncDetected = false;
        }

        var diagnostics = new UsbScanDiagnostics(
            dcimSubfolders,
            dcimFiles,
            cplFiles,
            syncDetected,
            earliest,
            latest);
        return new UsbMediaScanResult(files, diagnostics);
    }

    private static bool IsIgnoredMetadataDirectory(string name) =>
        string.IsNullOrEmpty(name) ||
        name.StartsWith('.') ||
        string.Equals(name, "MISC", StringComparison.OrdinalIgnoreCase);

    private static bool IsIgnoredMetadataFile(string name, long size)
    {
        if (string.IsNullOrEmpty(name) || name.StartsWith('.') || size <= 0)
        {
            return true;
        }

        string ext = Path.GetExtension(name);
        return NonMediaExtensions.Contains(ext);
    }

    private static string NormalizeDirectory(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "/";
        }

        string trimmed = path.Replace('\\', '/');
        if (!trimmed.StartsWith('/'))
        {
            trimmed = "/" + trimmed;
        }

        return trimmed.Length > 1 ? trimmed.TrimEnd('/') : trimmed;
    }

    private static string CombinePath(string directory, string name)
    {
        if (directory.EndsWith('/'))
        {
            return directory + name;
        }

        return directory + "/" + name;
    }
}
