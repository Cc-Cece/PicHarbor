using PicHarbor.Core.Platform;

namespace PicHarbor.Core.Util;

internal static class SecureTemporaryFile
{
    internal static string CreatePath(string prefix)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PicHarbor", "TemporaryAuth");
        Directory.CreateDirectory(directory);
        PlatformServices.SecureDirectory.RestrictToCurrentUser(directory);
        return Path.Combine(directory, prefix + "_" + Guid.NewGuid().ToString("N") + ".json");
    }
}
