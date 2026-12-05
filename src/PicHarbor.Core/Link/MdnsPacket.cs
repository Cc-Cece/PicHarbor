using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PicHarbor.Core.Link;

internal readonly record struct MdnsQuestion(string[] Labels, ushort Type, ushort Class)
{
    public bool UnicastRequested => (Class & MdnsPacket.UnicastResponseFlag) != 0;

    public ushort CleanClass => (ushort)(Class & 0x7FFF);
}

internal readonly record struct MdnsQuery(ushort TransactionId, IReadOnlyList<MdnsQuestion> Questions);

internal readonly record struct MdnsResourceRecord(string[] Labels, ushort Type, ushort Class, uint Ttl, byte[] RData);

internal static class MdnsPacket
{
    public const ushort TypeA = 1;
    public const ushort TypePtr = 12;
    public const ushort TypeTxt = 16;
    public const ushort TypeSrv = 33;
    public const ushort TypeAny = 255;

    public const ushort ClassIn = 1;
    public const ushort ClassAny = 255;
    public const ushort CacheFlushFlag = 0x8000;
    public const ushort UnicastResponseFlag = 0x8000;

    private const ushort ResponseAuthoritativeFlags = 0x8400; // QR=1, AA=1
    private const int HeaderLength = 12;
    private const int MaxPointerJumps = 16;

    public static bool TryParseQuery(ReadOnlySpan<byte> packet, out MdnsQuery query)
    {
        query = default;
        if (packet.Length < HeaderLength)
        {
            return false;
        }

        ushort id = BinaryPrimitives.ReadUInt16BigEndian(packet[0..2]);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..4]);
        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet[4..6]);

        // Must be a standard query: QR == 0 and Opcode == 0.
        if ((flags & 0x8000) != 0 || ((flags >> 11) & 0x0F) != 0 || qdCount == 0)
        {
            return false;
        }

        var questions = new List<MdnsQuestion>(Math.Min(qdCount, (ushort)32));
        int offset = HeaderLength;
        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadName(packet, ref offset, out string[] labels))
            {
                return false;
            }

            if (offset + 4 > packet.Length)
            {
                return false;
            }

            ushort qType = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset, 2));
            ushort qClass = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset + 2, 2));
            offset += 4;
            questions.Add(new MdnsQuestion(labels, qType, qClass));
        }

        query = new MdnsQuery(id, questions);
        return true;
    }

    public static byte[] BuildQuery(ushort transactionId, IReadOnlyList<MdnsQuestion> questions)
    {
        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], (ushort)questions.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..8], 0);
        BinaryPrimitives.WriteUInt16BigEndian(header[8..10], 0);
        BinaryPrimitives.WriteUInt16BigEndian(header[10..12], 0);
        stream.Write(header);

        Span<byte> qMeta = stackalloc byte[4];
        foreach (MdnsQuestion q in questions)
        {
            WriteLabels(stream, q.Labels);
            BinaryPrimitives.WriteUInt16BigEndian(qMeta[0..2], q.Type);
            BinaryPrimitives.WriteUInt16BigEndian(qMeta[2..4], q.Class);
            stream.Write(qMeta);
        }

        return stream.ToArray();
    }

    public static byte[] BuildResponse(
        ushort transactionId,
        IReadOnlyList<MdnsResourceRecord> answers,
        IReadOnlyList<MdnsResourceRecord>? additionals = null)
    {
        int additionalCount = additionals?.Count ?? 0;
        using var stream = new MemoryStream();
        Span<byte> header = stackalloc byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..2], transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], ResponseAuthoritativeFlags);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], 0);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..8], (ushort)answers.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[8..10], 0);
        BinaryPrimitives.WriteUInt16BigEndian(header[10..12], (ushort)additionalCount);
        stream.Write(header);

        foreach (MdnsResourceRecord rr in answers)
        {
            WriteResourceRecord(stream, rr);
        }

        if (additionals is not null)
        {
            foreach (MdnsResourceRecord rr in additionals)
            {
                WriteResourceRecord(stream, rr);
            }
        }

        return stream.ToArray();
    }

    public static bool TryParseResponse(
        ReadOnlySpan<byte> packet,
        out ushort transactionId,
        out List<MdnsResourceRecord> answers,
        out List<MdnsResourceRecord> additionals)
    {
        transactionId = 0;
        answers = [];
        additionals = [];
        if (packet.Length < HeaderLength)
        {
            return false;
        }

        transactionId = BinaryPrimitives.ReadUInt16BigEndian(packet[0..2]);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..4]);
        if ((flags & 0x8000) == 0)
        {
            return false;
        }

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet[4..6]);
        ushort anCount = BinaryPrimitives.ReadUInt16BigEndian(packet[6..8]);
        ushort nsCount = BinaryPrimitives.ReadUInt16BigEndian(packet[8..10]);
        ushort arCount = BinaryPrimitives.ReadUInt16BigEndian(packet[10..12]);

        int offset = HeaderLength;
        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadName(packet, ref offset, out _) || offset + 4 > packet.Length)
            {
                return false;
            }

            offset += 4;
        }

        for (int i = 0; i < anCount; i++)
        {
            if (!TryReadResourceRecord(packet, ref offset, out MdnsResourceRecord rr))
            {
                return false;
            }

            answers.Add(rr);
        }

        for (int i = 0; i < nsCount; i++)
        {
            if (!TryReadResourceRecord(packet, ref offset, out _))
            {
                return false;
            }
        }

        for (int i = 0; i < arCount; i++)
        {
            if (!TryReadResourceRecord(packet, ref offset, out MdnsResourceRecord rr))
            {
                return false;
            }

            additionals.Add(rr);
        }

        return true;
    }

    public static byte[] EncodeLabels(string[] labels)
    {
        using var stream = new MemoryStream();
        WriteLabels(stream, labels);
        return stream.ToArray();
    }

    public static byte[] EncodeSrvRData(ushort priority, ushort weight, ushort port, string[] targetLabels)
    {
        using var stream = new MemoryStream();
        Span<byte> prefix = stackalloc byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(prefix[0..2], priority);
        BinaryPrimitives.WriteUInt16BigEndian(prefix[2..4], weight);
        BinaryPrimitives.WriteUInt16BigEndian(prefix[4..6], port);
        stream.Write(prefix);
        WriteLabels(stream, targetLabels);
        return stream.ToArray();
    }

    public static byte[] EncodeARData(IPAddress ipv4)
    {
        if (ipv4.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("A record requires an IPv4 address.", nameof(ipv4));
        }

        return ipv4.GetAddressBytes();
    }

    public static bool LabelsEqualIgnoreCase(string[] left, string[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void WriteResourceRecord(Stream stream, MdnsResourceRecord rr)
    {
        WriteLabels(stream, rr.Labels);
        Span<byte> meta = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(meta[0..2], rr.Type);
        BinaryPrimitives.WriteUInt16BigEndian(meta[2..4], rr.Class);
        BinaryPrimitives.WriteUInt32BigEndian(meta[4..8], rr.Ttl);
        BinaryPrimitives.WriteUInt16BigEndian(meta[8..10], (ushort)rr.RData.Length);
        stream.Write(meta);
        stream.Write(rr.RData, 0, rr.RData.Length);
    }

    private static void WriteLabels(Stream stream, string[] labels)
    {
        foreach (string label in labels)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException($"DNS label '{label}' has invalid UTF-8 byte length {bytes.Length}.", nameof(labels));
            }

            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        stream.WriteByte(0x00);
    }

    private static bool TryReadResourceRecord(ReadOnlySpan<byte> packet, ref int offset, out MdnsResourceRecord record)
    {
        record = default;
        if (!TryReadName(packet, ref offset, out string[] labels) || offset + 10 > packet.Length)
        {
            return false;
        }

        ushort type = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset, 2));
        ushort rrClass = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset + 2, 2));
        uint ttl = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(offset + 4, 4));
        ushort rdLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset + 8, 2));
        offset += 10;
        if (offset + rdLength > packet.Length)
        {
            return false;
        }

        byte[] rdata = packet.Slice(offset, rdLength).ToArray();
        offset += rdLength;
        record = new MdnsResourceRecord(labels, type, rrClass, ttl, rdata);
        return true;
    }

    public static bool TryReadName(ReadOnlySpan<byte> packet, ref int offset, out string[] labels)
    {
        labels = [];
        var list = new List<string>();
        int cursor = offset;
        bool jumped = false;
        int jumps = 0;

        while (true)
        {
            if (cursor >= packet.Length)
            {
                return false;
            }

            byte len = packet[cursor];
            if (len == 0)
            {
                if (!jumped)
                {
                    offset = cursor + 1;
                }

                labels = list.ToArray();
                return true;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (cursor + 1 >= packet.Length || ++jumps > MaxPointerJumps)
                {
                    return false;
                }

                int pointer = ((len & 0x3F) << 8) | packet[cursor + 1];
                if (pointer >= packet.Length)
                {
                    return false;
                }

                if (!jumped)
                {
                    offset = cursor + 2;
                    jumped = true;
                }

                cursor = pointer;
                continue;
            }

            if ((len & 0xC0) != 0)
            {
                return false;
            }

            cursor++;
            if (cursor + len > packet.Length)
            {
                return false;
            }

            list.Add(Encoding.UTF8.GetString(packet.Slice(cursor, len)));
            cursor += len;
        }
    }
}
