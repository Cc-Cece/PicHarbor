using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PicHarbor.Core.Platform;

/// <summary>
/// Windows Recycle Bin implementation backed by <c>shell32.dll</c> <c>SHFileOperation</c> with <c>FOF_ALLOWUNDO</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBinService : IRecycleBinService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40;
    private const ushort FOF_NOCONFIRMATION = 0x10;
    private const ushort FOF_SILENT = 0x4;
    private const ushort FOF_NOERRORUI = 0x400;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCTW op);

    /// <inheritdoc />
    public void MoveDirectoryToRecycleBin(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(folder);
        }

        var op = new SHFILEOPSTRUCTW
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = folder + "\0",
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI),
        };

        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted)
        {
            throw new IOException($"Failed to move folder to the Recycle Bin (code {rc}).");
        }
    }
}
