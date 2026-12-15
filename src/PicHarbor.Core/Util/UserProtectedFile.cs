using System.Text;
using PicHarbor.Core.Platform;

namespace PicHarbor.Core.Util;

/// <summary>Current-user protection for rebuildable local metadata; portable archive data stays on member disks.</summary>
internal static class UserProtectedFile
{
    internal static string Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length > 0 && bytes[0] != (byte)'{')
        {
            bytes = PlatformServices.DataProtector.Unprotect(bytes);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    internal static void Write(string path, string text)
    {
        byte[] bytes = PlatformServices.DataProtector.Protect(Encoding.UTF8.GetBytes(text));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, path, overwrite: true);
    }
}
