using System.Runtime.InteropServices;
using StbImageWriteSharp;
using WriteColorComponents = StbImageWriteSharp.ColorComponents;

namespace PicHarbor.Server.Media;

public sealed record DecodedRgbaImage(byte[] Pixels, int Width, int Height, bool OrientationApplied);

/// <summary>
/// Optional fast-path interface for <see cref="IHeicDecoder"/> implementations that decode
/// directly to interleaved RGBA pixels in memory, avoiding intermediate PNG encode/decode steps.
/// </summary>
public interface IRgbaHeicDecoder : IHeicDecoder
{
    DecodedRgbaImage DecodeToRgba(string heicPath);
}

/// <summary>
/// Native <c>libheif</c> HEIC/HEIF decoder via lightweight P/Invoke.
/// Resolves bundled native libraries from <c>&lt;BaseDir&gt;/native/&lt;rid&gt;/</c> first,
/// then falls back to system library paths, and finally to <see cref="CliHeicDecoder"/> if unavailable.
/// </summary>
public sealed class LibHeifNativeDecoder : IRgbaHeicDecoder
{
    private const string LibraryName = "heif";
    private const int HeifColorspaceRgb = 1;
    private const int HeifChromaInterleavedRgba = 11;
    private const int HeifChannelInterleaved = 10;

    private static int resolverRegistered;
    private readonly CliHeicDecoder cliFallback;

    public LibHeifNativeDecoder(CliHeicDecoder? cliFallback = null)
    {
        this.cliFallback = cliFallback ?? new CliHeicDecoder();
        EnsureResolverRegistered();
    }

    public static bool IsNativeLibraryAvailable()
    {
        EnsureResolverRegistered();
        IntPtr handle = ResolveNativeLibrary(LibraryName, typeof(LibHeifNativeDecoder).Assembly, null);
        return handle != IntPtr.Zero;
    }

    public DecodedRgbaImage DecodeToRgba(string heicPath)
    {
        IntPtr ctx = IntPtr.Zero;
        IntPtr handle = IntPtr.Zero;
        IntPtr img = IntPtr.Zero;

        try
        {
            ctx = heif_context_alloc();
            if (ctx == IntPtr.Zero)
            {
                throw new UnsupportedMediaException("Failed to allocate libheif context.");
            }

            HeifError err = heif_context_read_from_file(ctx, heicPath, IntPtr.Zero);
            ThrowIfHeifError(err, "read HEIC container");

            err = heif_context_get_primary_image_handle(ctx, out handle);
            ThrowIfHeifError(err, "get HEIC primary image handle");

            err = heif_decode_image(handle, out img, HeifColorspaceRgb, HeifChromaInterleavedRgba, IntPtr.Zero);
            ThrowIfHeifError(err, "decode HEIC image");

            int width = heif_image_get_width(img, HeifChannelInterleaved);
            int height = heif_image_get_height(img, HeifChannelInterleaved);
            if (width <= 0 || height <= 0)
            {
                throw new UnsupportedMediaException("libheif returned invalid image dimensions.");
            }

            IntPtr plane = heif_image_get_plane_readonly(img, HeifChannelInterleaved, out int stride);
            if (plane == IntPtr.Zero || stride < width * 4)
            {
                throw new UnsupportedMediaException("libheif returned an invalid RGBA pixel plane.");
            }

            int rowBytes = width * 4;
            byte[] pixels = new byte[rowBytes * height];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(plane, y * stride), pixels, y * rowBytes, rowBytes);
            }

            // libheif applies EXIF orientation transformations by default during heif_decode_image.
            return new DecodedRgbaImage(pixels, width, height, OrientationApplied: true);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new NativeHeifUnavailableException("Native libheif library is not available on this host.", ex);
        }
        finally
        {
            if (img != IntPtr.Zero)
            {
                heif_image_release(img);
            }

            if (handle != IntPtr.Zero)
            {
                heif_image_handle_release(handle);
            }

            if (ctx != IntPtr.Zero)
            {
                heif_context_free(ctx);
            }
        }
    }

    public Stream DecodeToImageStream(string heicPath)
    {
        try
        {
            DecodedRgbaImage rgba = DecodeToRgba(heicPath);
            var ms = new MemoryStream();
            var writer = new ImageWriter();
            writer.WritePng(rgba.Pixels, rgba.Width, rgba.Height, WriteColorComponents.RedGreenBlueAlpha, ms);
            ms.Position = 0;
            return ms;
        }
        catch (NativeHeifUnavailableException)
        {
            return cliFallback.DecodeToImageStream(heicPath);
        }
    }

    internal Stream DecodeViaCliFallback(string heicPath) => cliFallback.DecodeToImageStream(heicPath);

    private static void ThrowIfHeifError(HeifError err, string operation)
    {
        if (err.Code == 0)
        {
            return;
        }

        string msg = err.Message != IntPtr.Zero
            ? Marshal.PtrToStringUTF8(err.Message) ?? $"code={err.Code}"
            : $"code={err.Code}";
        throw new UnsupportedMediaException($"libheif failed to {operation}: {msg}");
    }

    private static void EnsureResolverRegistered()
    {
        if (Interlocked.Exchange(ref resolverRegistered, 1) != 0)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(LibHeifNativeDecoder).Assembly, ResolveNativeLibrary);
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }

        // 1. Bundled native/<rid>/ directory alongside the server executable (debug fallback),
        //    then single-file extracted cache under <DataDir>/runtime-cache/native/<rid>/.
        string rid = Runtime.EmbeddedBundleExtractor.ResolveCurrentRid();
        string[] candidateDirs =
        [
            Path.Combine(AppContext.BaseDirectory, "native", rid),
            Runtime.EmbeddedBundleExtractor.NativeDir ?? ""
        ];
        foreach (string nativeDir in candidateDirs)
        {
            if (string.IsNullOrWhiteSpace(nativeDir) || !Directory.Exists(nativeDir))
            {
                continue;
            }

            PreloadBundledDependencies(nativeDir);
            foreach (string candidate in GetBundledHeifNames())
            {
                string fullPath = Path.Combine(nativeDir, candidate);
                if (File.Exists(fullPath) && NativeLibrary.TryLoad(fullPath, out IntPtr handle))
                {
                    return handle;
                }
            }
        }

        // 2. System library locations (Docker libheif1, Homebrew, distro packages).
        foreach (string candidate in GetSystemHeifCandidates())
        {
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static void PreloadBundledDependencies(string nativeDir)
    {
        if (OperatingSystem.IsWindows())
        {
            // Load MinGW / C++ / codec runtime DLLs in dependency order before libheif.dll.
            string[] orderedPrefixes =
            [
                "libwinpthread",
                "libgcc_s",
                "libstdc++",
                "libde265",
                "libaom",
                "libx265"
            ];

            string[] allDlls = Directory.GetFiles(nativeDir, "*.dll");
            var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string prefix in orderedPrefixes)
            {
                foreach (string dll in allDlls)
                {
                    string fileName = Path.GetFileName(dll);
                    if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && loaded.Add(dll))
                    {
                        NativeLibrary.TryLoad(dll, out _);
                    }
                }
            }

            foreach (string dll in allDlls)
            {
                string fileName = Path.GetFileName(dll);
                if (!fileName.StartsWith("libheif", StringComparison.OrdinalIgnoreCase)
                    && !fileName.Equals("heif.dll", StringComparison.OrdinalIgnoreCase)
                    && loaded.Add(dll))
                {
                    NativeLibrary.TryLoad(dll, out _);
                }
            }

            return;
        }

        string[] deps = OperatingSystem.IsMacOS()
            ? ["libde265.dylib", "libde265.0.dylib"]
            : ["libde265.so.0", "libde265.so"];

        foreach (string dep in deps)
        {
            string fullPath = Path.Combine(nativeDir, dep);
            if (File.Exists(fullPath))
            {
                NativeLibrary.TryLoad(fullPath, out _);
            }
        }
    }

    private static string[] GetBundledHeifNames()
    {
        if (OperatingSystem.IsWindows())
        {
            return ["libheif.dll", "heif.dll"];
        }

        if (OperatingSystem.IsMacOS())
        {
            return ["libheif.dylib", "libheif.1.dylib"];
        }

        return ["libheif.so.1", "libheif.so"];
    }

    private static string[] GetSystemHeifCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            return ["libheif.dll", "heif.dll"];
        }

        if (OperatingSystem.IsMacOS())
        {
            return
            [
                "libheif.dylib",
                "libheif.1.dylib",
                "/opt/homebrew/lib/libheif.dylib",
                "/usr/local/lib/libheif.dylib"
            ];
        }

        return ["libheif.so.1", "libheif.so"];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeifError
    {
        public int Code;
        public int Subcode;
        public IntPtr Message;
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr heif_context_alloc();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void heif_context_free(IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern HeifError heif_context_read_from_file(
        IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        IntPtr options);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern HeifError heif_context_get_primary_image_handle(IntPtr ctx, out IntPtr handle);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void heif_image_handle_release(IntPtr handle);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern HeifError heif_decode_image(
        IntPtr handle,
        out IntPtr img,
        int colorspace,
        int chroma,
        IntPtr options);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void heif_image_release(IntPtr img);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int heif_image_get_width(IntPtr img, int channel);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int heif_image_get_height(IntPtr img, int channel);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr heif_image_get_plane_readonly(IntPtr img, int channel, out int stride);
}

internal sealed class NativeHeifUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);
