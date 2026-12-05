using System.Diagnostics;
using System.IO;
using PicHarbor.AppServices.Abstractions;

namespace PicHarbor.Gui.Services;

internal sealed class WpfShellLauncher : IShellLauncher
{
    public static WpfShellLauncher Instance { get; } = new();

    public void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch
        {
            // Best-effort shell open.
        }
    }
}
