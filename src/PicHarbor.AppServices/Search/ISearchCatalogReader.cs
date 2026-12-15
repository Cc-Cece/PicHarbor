using PicHarbor.Core.Journal;
using PicHarbor.Core.Search;
using PicHarbor.Core.Storage;

namespace PicHarbor.AppServices.Search;

/// <summary>
/// Read/write seam over the archive catalog and transfer journal used by media search.
/// </summary>
public interface ISearchCatalogReader
{
    /// <summary>Returns whether the archive directory exists or has a cached library catalog.</summary>
    bool HasArchiveOrCatalog(string archivePath);

    /// <summary>Reads all search rows across the library (online and cached offline members).</summary>
    IReadOnlyList<ManifestSearchRow> ReadLibrarySearchRows(string archivePath);

    /// <summary>Reads search rows directly from the archive transfer journal.</summary>
    IReadOnlyList<ManifestSearchRow> ReadArchiveSearchRows(string archivePath);

    /// <summary>Returns the set of destination paths already synced to Google Photos.</summary>
    IReadOnlySet<string> GetGooglePhotosSyncedPaths(string archivePath);

    /// <summary>Adds manual selection keys for the specified sync target.</summary>
    void AddManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys);

    /// <summary>Removes manual selection keys for the specified sync target.</summary>
    void RemoveManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys);
}

/// <summary>
/// Default <see cref="ISearchCatalogReader"/> backed by <see cref="ArchiveRepository"/> and <see cref="TransferJournal"/>.
/// </summary>
public sealed class ArchiveSearchCatalogReader : ISearchCatalogReader
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public bool HasArchiveOrCatalog(string archivePath) =>
        !string.IsNullOrWhiteSpace(archivePath)
        && (Directory.Exists(archivePath) || LibraryCatalog.HasCachedCatalog(archivePath));

    /// <inheritdoc />
    public IReadOnlyList<ManifestSearchRow> ReadLibrarySearchRows(string archivePath) =>
        ArchiveRepository.ReadLibrarySearchRows(archivePath);

    /// <inheritdoc />
    public IReadOnlyList<ManifestSearchRow> ReadArchiveSearchRows(string archivePath)
    {
        using TransferJournal journal = TransferJournal.OpenReadOnly(archivePath);
        return journal.ReadSearchRows();
    }

    /// <inheritdoc />
    public IReadOnlySet<string> GetGooglePhotosSyncedPaths(string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return EmptySet;
        }

        try
        {
            using TransferJournal journal = TransferJournal.OpenReadOnly(archivePath);
            return journal.GetGooglePhotosSyncedDestPaths();
        }
        catch
        {
            return EmptySet;
        }
    }

    /// <inheritdoc />
    public void AddManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys)
    {
        if (selectionKeys.Count == 0 || string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using TransferJournal journal = TransferJournal.Open(archivePath);
        switch (target)
        {
            case ManualSelectionTarget.Unified:
                journal.BatchAddUnifiedManualSelections(iphoneDevice.FallbackKey, androidDeviceId, selectionKeys);
                break;
            case ManualSelectionTarget.IPhone:
                journal.BatchAddManualSelections(iphoneDevice, selectionKeys);
                break;
            case ManualSelectionTarget.Android:
                journal.BatchAddAndroidManualSelections(androidDeviceId, selectionKeys);
                break;
            case ManualSelectionTarget.GooglePhotos:
                journal.BatchAddGooglePhotosManualSelections(selectionKeys);
                break;
        }
    }

    /// <inheritdoc />
    public void RemoveManualSelections(
        string archivePath,
        ManualSelectionTarget target,
        IPhoneDeviceRef iphoneDevice,
        string androidDeviceId,
        IReadOnlyList<string> selectionKeys)
    {
        if (selectionKeys.Count == 0 || string.IsNullOrWhiteSpace(archivePath) || !Directory.Exists(archivePath))
        {
            return;
        }

        using TransferJournal journal = TransferJournal.Open(archivePath);
        switch (target)
        {
            case ManualSelectionTarget.Unified:
                journal.BatchRemoveUnifiedManualSelections(iphoneDevice.FallbackKey, androidDeviceId, selectionKeys);
                break;
            case ManualSelectionTarget.IPhone:
                journal.BatchRemoveManualSelections(iphoneDevice, selectionKeys);
                break;
            case ManualSelectionTarget.Android:
                journal.BatchRemoveAndroidManualSelections(androidDeviceId, selectionKeys);
                break;
            case ManualSelectionTarget.GooglePhotos:
                journal.BatchRemoveGooglePhotosManualSelections(selectionKeys);
                break;
        }
    }
}
