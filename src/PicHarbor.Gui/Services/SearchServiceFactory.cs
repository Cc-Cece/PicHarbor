using PicHarbor.AppServices.Search;

namespace PicHarbor.Gui.Services;

internal static class SearchServiceFactory
{
    public static (SearchSessionService Session, IThumbnailService Thumbnails) Create()
    {
        var session = new SearchSessionService(
            new ArchiveSearchCatalogReader(),
            WpfMediaMetadataProbe.Instance);
        return (session, WpfThumbnailService.Instance);
    }
}
