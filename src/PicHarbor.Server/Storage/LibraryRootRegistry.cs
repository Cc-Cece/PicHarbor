using PicHarbor.Core.Journal;
using PicHarbor.Core.Storage;
using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Storage;

public sealed record LibraryRoot(
    string Id,
    string Name,
    string RootPath,
    string? StorageRootPath = null,
    string? DriveLetter = null,
    long TotalBytes = 0,
    long AvailableFreeBytes = 0,
    bool HasArchive = false,
    bool IsPrimary = false,
    bool IsSystemDrive = false,
    bool IsUserAdded = false,
    bool IsInaccessible = false,
    string AccessState = "empty");

/// <summary>
/// Platform volume/drive discovery seam mirroring <see cref="LibraryStorageService.DiscoverVolumes"/>.
/// </summary>
public interface IVolumeDiscoveryProvider
{
    bool IsWindows { get; }

    IReadOnlyList<LibraryVolumeInfo> DiscoverWindowsVolumes(string? activeDriveLetter = null);

    (long TotalBytes, long AvailableFreeBytes) QuerySpace(string path);

    string GetDefaultHomeRoot();
}

public sealed class SystemVolumeDiscoveryProvider : IVolumeDiscoveryProvider
{
    public bool IsWindows => OperatingSystem.IsWindows();

    public IReadOnlyList<LibraryVolumeInfo> DiscoverWindowsVolumes(string? activeDriveLetter = null) =>
        LibraryStorageService.DiscoverVolumes(activeDriveLetter);

    public (long TotalBytes, long AvailableFreeBytes) QuerySpace(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                return (0, 0);
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? (drive.TotalSize, drive.AvailableFreeSpace) : (0, 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    public string GetDefaultHomeRoot() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}

/// <summary>
/// Unified archive root registry mirroring WPF <see cref="LibraryStorageService"/> rules on Windows
/// (drive scan: system drive <c>%USERPROFILE%/Pictures/PicHarbor</c>, other drives <c>&lt;Drive&gt;:/Pictures/PicHarbor</c>),
/// configured root list (<c>&lt;root&gt;/Pictures/PicHarbor</c>, default user home) on macOS/Linux,
/// and backward-compatible explicit <c>PicHarbor:Libraries</c> configuration.
/// </summary>
public sealed class LibraryRootRegistry
{
    private readonly object sync = new();
    private readonly List<LibraryRootConfig> explicitConfigs;
    private readonly ServerSettingsStore? settingsStore;
    private readonly IVolumeDiscoveryProvider discovery;
    private readonly bool enableAutoDiscovery;

    private List<LibraryRoot> roots = [];
    private Dictionary<string, LibraryRoot> byId = new(StringComparer.OrdinalIgnoreCase);

    public LibraryRootRegistry(IEnumerable<LibraryRootConfig> configs)
        : this(configs, settingsStore: null, discovery: null, enableAutoDiscovery: false)
    {
    }

    public LibraryRootRegistry(
        IEnumerable<LibraryRootConfig> configs,
        ServerSettingsStore? settingsStore,
        IVolumeDiscoveryProvider? discovery = null,
        bool? enableAutoDiscovery = null)
    {
        explicitConfigs = configs.ToList();
        this.settingsStore = settingsStore;
        this.discovery = discovery ?? new SystemVolumeDiscoveryProvider();
        this.enableAutoDiscovery = enableAutoDiscovery ?? explicitConfigs.Count == 0;
        Refresh();
    }

    public IReadOnlyList<LibraryRoot> All
    {
        get
        {
            lock (sync)
            {
                return roots.ToList();
            }
        }
    }

    public bool TryGet(string libraryId, out LibraryRoot? root)
    {
        lock (sync)
        {
            return byId.TryGetValue(libraryId, out root);
        }
    }

    public LibraryRoot? GetPrimaryRoot()
    {
        lock (sync)
        {
            return roots.FirstOrDefault(r => r.IsPrimary) ?? roots.FirstOrDefault();
        }
    }

    public string? PrimaryRootId => GetPrimaryRoot()?.Id;

    public void Refresh()
    {
        PersistedServerSettings persisted = settingsStore?.Snapshot() ?? new PersistedServerSettings(ConfiguredRoots: []);
        string? desiredPrimary = persisted.PrimaryRootId;

        var discovered = new List<LibraryRoot>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfUnique(LibraryRoot candidate)
        {
            if (seenIds.Add(candidate.Id) && seenPaths.Add(candidate.RootPath))
            {
                discovered.Add(candidate);
            }
        }

        // 1. Backward-compatible explicit PicHarbor:Libraries entries (each Path is treated as a direct archive root)
        int explicitIdx = 1;
        foreach (LibraryRootConfig cfg in explicitConfigs)
        {
            if (string.IsNullOrWhiteSpace(cfg.Path))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(cfg.Path.Trim());
            string id = string.IsNullOrWhiteSpace(cfg.Id) ? $"lib-{explicitIdx}" : cfg.Id.Trim();
            string name = string.IsNullOrWhiteSpace(cfg.Name)
                ? Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : cfg.Name.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = id;
            }

            (long total, long free) = discovery.QuerySpace(fullPath);
            (bool hasArchive, bool isInaccessible, string accessState) = ProbeRootAccess(fullPath);
            AddIfUnique(new LibraryRoot(
                Id: id,
                Name: name,
                RootPath: fullPath,
                StorageRootPath: fullPath,
                DriveLetter: discovery.IsWindows ? LibraryStorageService.NormalizeDriveLetter(Path.GetPathRoot(fullPath)) : null,
                TotalBytes: total,
                AvailableFreeBytes: free,
                HasArchive: hasArchive,
                IsPrimary: false,
                IsSystemDrive: false,
                IsUserAdded: false,
                IsInaccessible: isInaccessible,
                AccessState: accessState));
            explicitIdx++;
        }

        // 2. Auto-discovery when no explicit PicHarbor:Libraries override is present
        if (enableAutoDiscovery)
        {
            if (discovery.IsWindows)
            {
                foreach (LibraryVolumeInfo vol in discovery.DiscoverWindowsVolumes())
                {
                    string letterToken = vol.DriveLetter.TrimEnd(':').ToLowerInvariant();
                    string id = $"drive-{letterToken}";
                    string name = string.IsNullOrWhiteSpace(vol.VolumeLabel)
                        ? vol.DriveLetter
                        : $"{vol.DriveLetter} ({vol.VolumeLabel})";
                    (bool hasArchive, bool isInaccessible, string accessState) = ProbeRootAccess(vol.RootPath, vol.HasExistingLibrary);
                    AddIfUnique(new LibraryRoot(
                        Id: id,
                        Name: name,
                        RootPath: vol.RootPath,
                        StorageRootPath: vol.DriveLetter,
                        DriveLetter: vol.DriveLetter,
                        TotalBytes: vol.TotalBytes,
                        AvailableFreeBytes: vol.AvailableFreeBytes,
                        HasArchive: hasArchive,
                        IsPrimary: false,
                        IsSystemDrive: vol.IsSystemDrive,
                        IsUserAdded: false,
                        IsInaccessible: isInaccessible,
                        AccessState: accessState));
                }
            }
            else if (persisted.ConfiguredRoots is not { Count: > 0 })
            {
                string home = discovery.GetDefaultHomeRoot();
                if (!string.IsNullOrWhiteSpace(home))
                {
                    string archivePath = ResolveArchivePathForStorageRoot(home);
                    (long total, long free) = discovery.QuerySpace(home);
                    (bool hasArchive, bool isInaccessible, string accessState) = ProbeRootAccess(archivePath);
                    AddIfUnique(new LibraryRoot(
                        Id: "home",
                        Name: "Home",
                        RootPath: archivePath,
                        StorageRootPath: Path.GetFullPath(home),
                        DriveLetter: null,
                        TotalBytes: total,
                        AvailableFreeBytes: free,
                        HasArchive: hasArchive,
                        IsPrimary: false,
                        IsSystemDrive: true,
                        IsUserAdded: false,
                        IsInaccessible: isInaccessible,
                        AccessState: accessState));
                }
            }
        }

        // 3. User-added storage roots from server-settings.json (macOS/Linux and explicit Windows paths)
        foreach (ConfiguredStorageRoot cfg in persisted.ConfiguredRoots ?? [])
        {
            if (string.IsNullOrWhiteSpace(cfg.Path))
            {
                continue;
            }

            string storageRoot = Path.GetFullPath(cfg.Path.Trim());
            string archivePath = ResolveArchivePathForStorageRoot(storageRoot);
            (long total, long free) = discovery.QuerySpace(storageRoot);
            (bool hasArchive, bool isInaccessible, string accessState) = ProbeRootAccess(archivePath);
            AddIfUnique(new LibraryRoot(
                Id: cfg.Id,
                Name: cfg.Name,
                RootPath: archivePath,
                StorageRootPath: storageRoot,
                DriveLetter: discovery.IsWindows ? LibraryStorageService.NormalizeDriveLetter(Path.GetPathRoot(archivePath)) : null,
                TotalBytes: total,
                AvailableFreeBytes: free,
                HasArchive: hasArchive,
                IsPrimary: false,
                IsSystemDrive: false,
                IsUserAdded: true,
                IsInaccessible: isInaccessible,
                AccessState: accessState));
        }

        // Determine primary root: persisted choice > first existing archive > first inaccessible archive > first discovered root
        int primaryIndex = -1;
        if (!string.IsNullOrWhiteSpace(desiredPrimary))
        {
            primaryIndex = discovered.FindIndex(r => string.Equals(r.Id, desiredPrimary, StringComparison.OrdinalIgnoreCase));
        }

        if (primaryIndex < 0)
        {
            primaryIndex = discovered.FindIndex(r => r.HasArchive);
        }

        if (primaryIndex < 0)
        {
            primaryIndex = discovered.FindIndex(r => r.IsInaccessible);
        }

        if (primaryIndex < 0 && discovered.Count > 0)
        {
            primaryIndex = 0;
        }

        if (primaryIndex >= 0)
        {
            discovered[primaryIndex] = discovered[primaryIndex] with { IsPrimary = true };
        }

        lock (sync)
        {
            roots = discovered;
            byId = discovered.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool TrySetPrimaryRoot(string rootId)
    {
        Refresh();
        if (!TryGet(rootId, out LibraryRoot? target))
        {
            return false;
        }

        settingsStore?.Update(s => s with { PrimaryRootId = target!.Id });
        Refresh();
        return true;
    }

    public LibraryRoot AddUserRoot(string rawPath, string? name = null)
    {
        string storageRoot = Path.GetFullPath(rawPath.Trim());
        string archivePath = ResolveArchivePathForStorageRoot(storageRoot);
        string resolvedName = string.IsNullOrWhiteSpace(name)
            ? Path.GetFileName(storageRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : name.Trim();
        if (string.IsNullOrWhiteSpace(resolvedName))
        {
            resolvedName = storageRoot;
        }

        string id = "root-" + Guid.NewGuid().ToString("N")[..8];
        settingsStore?.Update(s =>
        {
            var list = new List<ConfiguredStorageRoot>(s.ConfiguredRoots ?? []);
            list.Add(new ConfiguredStorageRoot(id, resolvedName, storageRoot));
            return s with { ConfiguredRoots = list };
        });

        Refresh();
        return TryGet(id, out LibraryRoot? added)
            ? added!
            : new LibraryRoot(id, resolvedName, archivePath, storageRoot, IsUserAdded: true);
    }

    public (bool Removed, string? ErrorCode) RemoveUserRoot(string rootId)
    {
        if (!TryGet(rootId, out LibraryRoot? target))
        {
            return (false, "ROOT_NOT_FOUND");
        }

        if (!target!.IsUserAdded)
        {
            return (false, "CANNOT_REMOVE_BUILTIN_ROOT");
        }

        settingsStore?.Update(s =>
        {
            var list = (s.ConfiguredRoots ?? [])
                .Where(r => !string.Equals(r.Id, rootId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            string? nextPrimary = string.Equals(s.PrimaryRootId, rootId, StringComparison.OrdinalIgnoreCase)
                ? null
                : s.PrimaryRootId;
            return s with { ConfiguredRoots = list, PrimaryRootId = nextPrimary };
        });

        Refresh();
        return (true, null);
    }

    private static (bool HasArchive, bool IsInaccessible, string AccessState) ProbeRootAccess(
        string rootPath,
        bool discoveryReportedArchive = false)
    {
        TransferJournal.ArchiveAccessState probed = TransferJournal.ProbeArchiveAccess(rootPath);
        if (probed == TransferJournal.ArchiveAccessState.Inaccessible)
        {
            return (false, true, "inaccessible");
        }

        if (probed == TransferJournal.ArchiveAccessState.Accessible || discoveryReportedArchive)
        {
            return (true, false, "accessible");
        }

        return (false, false, "empty");
    }

    public static string ResolveArchivePathForStorageRoot(string storageRoot)
    {
        string full = Path.GetFullPath(storageRoot.Trim());
        if (File.Exists(TransferJournal.ResolveDatabasePath(full)))
        {
            return full;
        }

        string leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.Equals(leaf, LibraryStorageService.StandardFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return Path.Combine(full, "Pictures", LibraryStorageService.StandardFolderName);
    }
}
