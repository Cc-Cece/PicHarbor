using System.Text;

namespace PicHarbor.Core.Link;

/// <summary>
/// RFC 6763 §6 encoder and decoder for DNS-SD TXT record payloads.
/// Each entry is encoded as a single length byte (0-255) followed by UTF-8 <c>key=value</c> bytes.
/// </summary>
public static class MdnsTxtRecord
{
    /// <summary>Maximum encoded byte length of a single TXT character-string (RFC 1035 / RFC 6763).</summary>
    public const int MaxEntryBytes = 255;

    /// <summary>
    /// Encodes key-value pairs into DNS-SD TXT RDATA wire bytes.
    /// Keys are sorted ordinally for deterministic output; values exceeding the 255-byte entry cap
    /// are truncated cleanly on a UTF-8 rune boundary.
    /// </summary>
    public static byte[] Encode(IReadOnlyDictionary<string, string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return [0x00];
        }

        using var buffer = new MemoryStream();
        foreach (KeyValuePair<string, string> pair in entries.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            ValidateKey(pair.Key);
            string value = pair.Value ?? string.Empty;
            byte[] encoded = EncodeEntry(pair.Key, value);
            buffer.WriteByte((byte)encoded.Length);
            buffer.Write(encoded, 0, encoded.Length);
        }

        return buffer.Length == 0 ? [0x00] : buffer.ToArray();
    }

    /// <summary>
    /// Decodes DNS-SD TXT RDATA wire bytes into a case-insensitive key-value dictionary (RFC 6763 §6.4).
    /// When a key appears more than once, the first occurrence wins.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Decode(ReadOnlySpan<byte> rdata)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int offset = 0;
        while (offset < rdata.Length)
        {
            int length = rdata[offset++];
            if (length == 0)
            {
                continue;
            }

            if (offset + length > rdata.Length)
            {
                throw new FormatException($"TXT record entry length {length} exceeds remaining {rdata.Length - offset} bytes.");
            }

            string text = Encoding.UTF8.GetString(rdata.Slice(offset, length));
            offset += length;

            int eq = text.IndexOf('=');
            if (eq == 0)
            {
                // RFC 6763 §6.4: leading '=' is invalid and must be ignored.
                continue;
            }

            if (eq < 0)
            {
                result.TryAdd(text, string.Empty);
            }
            else
            {
                string key = text[..eq];
                string value = text[(eq + 1)..];
                result.TryAdd(key, value);
            }
        }

        return result;
    }

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            throw new ArgumentException("TXT record key must not be empty.", nameof(key));
        }

        if (key.Length > MaxEntryBytes - 1)
        {
            throw new ArgumentException($"TXT record key '{key}' exceeds maximum length.", nameof(key));
        }

        foreach (char ch in key)
        {
            if (ch < 0x20 || ch > 0x7E || ch == '=')
            {
                throw new ArgumentException($"TXT record key '{key}' contains invalid character '{ch}'.", nameof(key));
            }
        }
    }

    private static byte[] EncodeEntry(string key, string value)
    {
        string prefix = key + "=";
        int prefixBytes = Encoding.UTF8.GetByteCount(prefix);
        int maxValueBytes = MaxEntryBytes - prefixBytes;
        string truncatedValue = TruncateUtf8(value, maxValueBytes);
        return Encoding.UTF8.GetBytes(prefix + truncatedValue);
    }

    internal static string TruncateUtf8(string text, int maxBytes)
    {
        if (maxBytes <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        int used = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int runeBytes = rune.Utf8SequenceLength;
            if (used + runeBytes > maxBytes)
            {
                break;
            }

            sb.Append(rune);
            used += runeBytes;
        }

        return sb.ToString();
    }
}
