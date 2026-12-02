using System.Buffers.Binary;
using System.Text;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif.Makernotes;
using MetadataExtractor.Formats.QuickTime;

namespace PicHarbor.Core.GooglePhotos;

/// <summary>Result of inspecting a still image for embedded Motion Photo structure.</summary>
public enum MotionContainerState
{
    /// <summary>No motion-photo marker detected.</summary>
    None,

    /// <summary>Confirmed embedded motion-photo container with valid video payload.</summary>
    ConfirmedMotionPhoto,

    /// <summary>Motion-photo marker detected, but embedded video structure could not be confirmed.</summary>
    UnknownMotionStructure,
}

/// <summary>
/// Extracts Apple Live Photo content identifiers (HEIC/JPEG/MOV) and validates embedded Motion Photo structure.
/// Never throws on malformed or unreadable files; missing metadata is treated as absent.
/// </summary>
public static class LivePhotoMetadataReader
{
    private const int AppleContentIdentifierTag = 17; // 0x0011 in Apple Makernote
    private static readonly byte[] QtContentIdKey = Encoding.ASCII.GetBytes("com.apple.quicktime.content.identifier");
    private static readonly byte[] AppleContentIdAscii = Encoding.ASCII.GetBytes("AppleContentIdentifier:");
    private static readonly byte[] FtypFourCc = Encoding.ASCII.GetBytes("ftyp");
    private static readonly byte[] MpvdFourCc = Encoding.ASCII.GetBytes("mpvd");

    /// <summary>
    /// Reads the Apple Live Photo content identifier from a HEIC/JPEG photo or MOV/MP4 video.
    /// Returns <see langword="null"/> when no identifier can be extracted.
    /// </summary>
    public static string? ReadContentIdentifier(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        string ext = Path.GetExtension(filePath);
        bool isVideo = ext.Equals(".mov", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase);

        // 1. Standard MetadataExtractor path (handles real iPhone HEIC, JPEG, and MOV files).
        string? fromExtractor = TryReadViaMetadataExtractor(filePath);
        if (!string.IsNullOrWhiteSpace(fromExtractor))
        {
            return fromExtractor;
        }

        // 2. Lightweight binary fallback (handles QuickTime meta/keys/ilst atoms and minimal containers).
        return isVideo
            ? TryReadQuickTimeContentIdentifierBinary(filePath)
            : TryReadImageContentIdentifierBinary(filePath);
    }

    /// <summary>
    /// Inspects whether a still image is a confirmed embedded Motion Photo, has an unverified/corrupt
    /// motion marker, or is a normal still image.
    /// </summary>
    public static MotionContainerState InspectMotionContainer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return MotionContainerState.None;
        }

        bool hasMarker = MotionPhotoMux.IsMotionContainer(filePath) || HasMicroVideoMarker(filePath);
        if (!hasMarker)
        {
            return MotionContainerState.None;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 64)
            {
                return MotionContainerState.UnknownMotionStructure;
            }

            byte[] head = ReadSlice(filePath, 0, (int)Math.Min(info.Length, 512 * 1024));
            bool isJpeg = head.Length > 2 && head[0] == 0xFF && head[1] == 0xD8;
            bool isHeif = head.Length >= 12 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p';

            if (!isJpeg && !isHeif)
            {
                return MotionContainerState.UnknownMotionStructure;
            }

            string xmpText = Encoding.ASCII.GetString(head);
            if (info.Length > head.Length)
            {
                byte[] tail = ReadSlice(filePath, info.Length - Math.Min(64 * 1024, info.Length), (int)Math.Min(64 * 1024, info.Length));
                xmpText += Encoding.ASCII.GetString(tail);
            }

            long? videoLength = ExtractEmbeddedVideoLength(xmpText);
            if (videoLength is not > 16 || videoLength.Value >= info.Length)
            {
                return MotionContainerState.UnknownMotionStructure;
            }

            long videoStart = info.Length - videoLength.Value;
            if (isHeif)
            {
                // HEIC Motion Photo places an 'mpvd' box immediately before the embedded MP4/MOV video.
                if (videoStart >= 8)
                {
                    byte[] boxHdr = ReadSlice(filePath, videoStart - 8, 8);
                    if (boxHdr.Length == 8 && boxHdr.AsSpan(4, 4).SequenceEqual(MpvdFourCc))
                    {
                        return MotionContainerState.ConfirmedMotionPhoto;
                    }
                }
            }

            // Check that the embedded video payload starts with an ISO BMFF 'ftyp' box (standard MP4/MOV).
            byte[] probe = ReadSlice(filePath, videoStart, (int)Math.Min(64, info.Length - videoStart));
            if (probe.Length >= 8 && probe.AsSpan(4, 4).SequenceEqual(FtypFourCc))
            {
                return MotionContainerState.ConfirmedMotionPhoto;
            }

            // Some cameras place padding before 'ftyp'; check within the first 64 bytes of the video payload.
            if (IndexOf(probe, FtypFourCc) >= 4)
            {
                return MotionContainerState.ConfirmedMotionPhoto;
            }

            return MotionContainerState.UnknownMotionStructure;
        }
        catch (IOException)
        {
            return MotionContainerState.UnknownMotionStructure;
        }
        catch (UnauthorizedAccessException)
        {
            return MotionContainerState.UnknownMotionStructure;
        }
    }

    private static string? TryReadViaMetadataExtractor(string filePath)
    {
        try
        {
            IReadOnlyList<MetadataExtractor.Directory> directories = ImageMetadataReader.ReadMetadata(filePath);
            foreach (MetadataExtractor.Directory dir in directories)
            {
                if (dir is AppleMakernoteDirectory apple)
                {
                    string? desc = apple.GetDescription(AppleContentIdentifierTag);
                    if (IsPlausibleIdentifier(desc)) return desc!.Trim();
                }

                if (dir is QuickTimeMetadataHeaderDirectory qtMeta)
                {
                    foreach (Tag tag in qtMeta.Tags)
                    {
                        if (tag.Name.Contains("Content Identifier", StringComparison.OrdinalIgnoreCase)
                            || tag.Name.Equals("com.apple.quicktime.content.identifier", StringComparison.OrdinalIgnoreCase))
                        {
                            if (IsPlausibleIdentifier(tag.Description)) return tag.Description!.Trim();
                        }
                    }
                }

                foreach (Tag tag in dir.Tags)
                {
                    if (tag.Name.Equals("Content Identifier", StringComparison.OrdinalIgnoreCase)
                        || tag.Name.Equals("com.apple.quicktime.content.identifier", StringComparison.OrdinalIgnoreCase))
                    {
                        if (IsPlausibleIdentifier(tag.Description)) return tag.Description!.Trim();
                    }
                }
            }
        }
        catch
        {
            // Ignore parser failures on unsupported/truncated files; binary fallback runs next.
        }

        return null;
    }

    private static string? TryReadQuickTimeContentIdentifierBinary(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < QtContentIdKey.Length + 8) return null;

            // Scan head (up to 512 KB) and tail (up to 512 KB) where QuickTime 'moov'/'meta' atoms reside.
            int headLen = (int)Math.Min(info.Length, 512 * 1024);
            string? id = ExtractQtIdentifierFromBuffer(ReadSlice(filePath, 0, headLen));
            if (id is not null) return id;

            if (info.Length > headLen)
            {
                int tailLen = (int)Math.Min(info.Length, 512 * 1024);
                id = ExtractQtIdentifierFromBuffer(ReadSlice(filePath, info.Length - tailLen, tailLen));
                if (id is not null) return id;
            }
        }
        catch
        {
        }

        return null;
    }

    private static string? ExtractQtIdentifierFromBuffer(byte[] buf)
    {
        int keyPos = IndexOf(buf, QtContentIdKey);
        if (keyPos < 0) return null;

        // Look forward for a QuickTime 'data' atom (length + 'data' + 4-byte type + 4-byte locale + UTF-8 value)
        // or a simple value following the key in synthetic containers.
        int searchStart = keyPos + QtContentIdKey.Length;
        int searchLimit = Math.Min(buf.Length, searchStart + 1024);
        byte[] dataFourCc = Encoding.ASCII.GetBytes("data");
        int dataPos = IndexOf(buf, dataFourCc, searchStart, searchLimit - searchStart);
        if (dataPos >= 4 && dataPos + 12 < buf.Length)
        {
            uint atomSize = BinaryPrimitives.ReadUInt32BigEndian(buf.AsSpan(dataPos - 4, 4));
            if (atomSize > 16 && atomSize <= 256 && dataPos - 4 + (int)atomSize <= buf.Length)
            {
                int payloadStart = dataPos + 12; // skip 'data' (4) + type (4) + locale (4)
                int payloadLen = (int)atomSize - 16;
                string val = Encoding.UTF8.GetString(buf, payloadStart, payloadLen).Trim('\0', ' ', '\r', '\n');
                if (IsPlausibleIdentifier(val)) return val;
            }
        }

        // Fallback: key=value marker (used by minimal test fixtures)
        if (searchStart < buf.Length && buf[searchStart] == (byte)'=')
        {
            int valStart = searchStart + 1;
            int valEnd = valStart;
            while (valEnd < Math.Min(buf.Length, valStart + 128) && buf[valEnd] >= 0x21 && buf[valEnd] <= 0x7E)
            {
                valEnd++;
            }
            if (valEnd > valStart)
            {
                string val = Encoding.ASCII.GetString(buf, valStart, valEnd - valStart).Trim();
                if (IsPlausibleIdentifier(val)) return val;
            }
        }

        return null;
    }

    private static string? TryReadImageContentIdentifierBinary(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 16) return null;
            int headLen = (int)Math.Min(info.Length, 512 * 1024);
            byte[] buf = ReadSlice(filePath, 0, headLen);

            // Check explicit AppleContentIdentifier:<value> or com.apple.quicktime.content.identifier=<value>
            int pos = IndexOf(buf, AppleContentIdAscii);
            if (pos >= 0)
            {
                int valStart = pos + AppleContentIdAscii.Length;
                int valEnd = valStart;
                while (valEnd < Math.Min(buf.Length, valStart + 128) && buf[valEnd] >= 0x21 && buf[valEnd] <= 0x7E)
                {
                    valEnd++;
                }
                if (valEnd > valStart)
                {
                    string val = Encoding.ASCII.GetString(buf, valStart, valEnd - valStart).Trim();
                    if (IsPlausibleIdentifier(val)) return val;
                }
            }

            return ExtractQtIdentifierFromBuffer(buf);
        }
        catch
        {
            return null;
        }
    }

    private static bool HasMicroVideoMarker(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 16) return false;
            int headLen = (int)Math.Min(info.Length, 512 * 1024);
            string headText = Encoding.ASCII.GetString(ReadSlice(filePath, 0, headLen));
            return headText.Contains("MicroVideo", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static long? ExtractEmbeddedVideoLength(string xmpText)
    {
        // Google Motion Photo XMP: Semantic="MotionPhoto" ... Item:Length="12345"
        int mpIdx = xmpText.IndexOf("Semantic=\"MotionPhoto\"", StringComparison.Ordinal);
        if (mpIdx >= 0)
        {
            int lenIdx = xmpText.IndexOf("Length=\"", mpIdx, StringComparison.Ordinal);
            if (lenIdx >= 0 && lenIdx - mpIdx < 256)
            {
                long? parsed = ParseQuotedInt64(xmpText, lenIdx + "Length=\"".Length);
                if (parsed.HasValue) return parsed;
            }
        }

        // Legacy Google MicroVideo XMP: GCamera:MicroVideoOffset="12345"
        int mvIdx = xmpText.IndexOf("MicroVideoOffset=\"", StringComparison.Ordinal);
        if (mvIdx >= 0)
        {
            return ParseQuotedInt64(xmpText, mvIdx + "MicroVideoOffset=\"".Length);
        }

        return null;
    }

    private static long? ParseQuotedInt64(string text, int start)
    {
        int end = text.IndexOf('"', start);
        if (end <= start) return null;
        return long.TryParse(text.AsSpan(start, end - start), out long val) ? val : null;
    }

    private static byte[] ReadSlice(string path, long offset, int count)
    {
        byte[] buffer = new byte[count];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(offset, SeekOrigin.Begin);
        int read = stream.Read(buffer, 0, count);
        if (read == count) return buffer;
        Array.Resize(ref buffer, read);
        return buffer;
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int startIndex = 0, int? maxLength = null)
    {
        int limit = maxLength.HasValue ? Math.Min(haystack.Length, startIndex + maxLength.Value) : haystack.Length;
        if (needle.Length == 0 || limit - startIndex < needle.Length) return -1;
        return haystack.AsSpan(startIndex, limit - startIndex).IndexOf(needle) is int rel and >= 0
            ? startIndex + rel
            : -1;
    }

    private static bool IsPlausibleIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return trimmed.Length is >= 4 and <= 128;
    }
}
