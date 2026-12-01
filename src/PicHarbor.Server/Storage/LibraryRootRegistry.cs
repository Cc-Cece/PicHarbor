using PicHarbor.Server.Configuration;

namespace PicHarbor.Server.Storage;

public sealed record LibraryRoot(string Id, string Name, string RootPath);

public sealed class LibraryRootRegistry
{
    private readonly List<LibraryRoot> roots = new();
    private readonly Dictionary<string, LibraryRoot> byId = new(StringComparer.OrdinalIgnoreCase);

    public LibraryRootRegistry(IEnumerable<LibraryRootConfig> configs)
    {
        int index = 1;
        foreach (LibraryRootConfig cfg in configs)
        {
            if (string.IsNullOrWhiteSpace(cfg.Path))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(cfg.Path.Trim());
            string id = string.IsNullOrWhiteSpace(cfg.Id) ? $"lib-{index}" : cfg.Id.Trim();
            string name = string.IsNullOrWhiteSpace(cfg.Name) ? Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) : cfg.Name.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = id;
            }

            var root = new LibraryRoot(id, name, fullPath);
            if (byId.TryAdd(id, root))
            {
                roots.Add(root);
                index++;
            }
        }
    }

    public IReadOnlyList<LibraryRoot> All => roots;

    public bool TryGet(string libraryId, out LibraryRoot? root) =>
        byId.TryGetValue(libraryId, out root);
}
