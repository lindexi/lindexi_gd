using System.Buffers.Binary;
using System.IO;

namespace FontCoverageViewer;

internal static class TrueTypeCharacterMap
{
    private const uint TrueTypeVersion = 0x00010000;
    private const uint OpenTypeCffVersion = 0x4F54544F; // OTTO
    private const uint CffTag = 0x43464620; // CFF + space
    private const uint Cff2Tag = 0x43464632;
    private const uint CmapTag = 0x636D6170;
    private const uint HeadTag = 0x68656164;
    private const uint DsigTag = 0x44534947;
    internal const uint FvarTag = 0x66766172;
    internal const uint Os2Tag = 0x4F532F32;
    private const uint PostTag = 0x706F7374;

    internal static string GetExtension(ReadOnlySpan<byte> header) =>
        BinaryPrimitives.TryReadUInt32BigEndian(header, out uint version) ? version switch
        {
            TrueTypeVersion => ".ttf",
            OpenTypeCffVersion => ".otf",
            _ => throw new InvalidDataException("仅支持单字体面的 TTF 或 OTF 文件。")
        } : throw new InvalidDataException("字体文件头不完整。");

    internal static Dictionary<uint, ReadOnlyMemory<byte>> ReadTables(byte[] font)
    {
        string extension = GetExtension(font);
        if (font.Length < 12)
            throw new InvalidDataException("字体文件头不完整。");

        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        int directoryEnd = 12 + count * 16;
        if (directoryEnd > font.Length)
            throw new InvalidDataException("字体表目录不完整。");

        var tables = new Dictionary<uint, ReadOnlyMemory<byte>>(count);
        for (int i = 0; i < count; i++)
        {
            var entry = font.AsSpan(12 + i * 16, 16);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(entry);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if (offset < directoryEnd || (ulong)offset + length > (ulong)font.Length ||
                !tables.TryAdd(tag, font.AsMemory((int)offset, (int)length)))
                throw new InvalidDataException("字体表目录包含无效条目。");
        }

        if (tables.ContainsKey(Cff2Tag))
            throw new NotSupportedException("暂不支持 CFF2 轮廓，请选择静态 CFF 格式的 OTF 字体。");
        if (extension == ".otf" && (!tables.TryGetValue(CffTag, out var cff) || cff.IsEmpty))
            throw new InvalidDataException("OTF 字体缺少 CFF 轮廓表。");
        return tables;
    }

    internal static byte[] KeepOnly(byte[] font, IReadOnlyDictionary<int, ushort> glyphs, bool markRegular)
    {
        var tables = ReadTables(font);
        if (tables.ContainsKey(FvarTag))
            throw new InvalidDataException("裁剪结果仍含可变轴，未保存静态字体。");
        if (!tables.TryGetValue(HeadTag, out var originalHead) || originalHead.Length < 54 || !tables.ContainsKey(CmapTag))
            throw new InvalidDataException("裁剪结果缺少必需的字体表。");

        // Subsetting by glyph can retain aliases or component mappings outside the requested repertoire.
        tables[CmapTag] = BuildCmap(glyphs);
        tables.Remove(DsigTag);
        byte[] head = originalHead.ToArray();
        head.AsSpan(8, 4).Clear();
        if (markRegular)
        {
            if (!tables.TryGetValue(Os2Tag, out var originalOs2) || originalOs2.Length < 64)
                throw new InvalidDataException("静态实例缺少有效的 OS/2 表。");
            byte[] os2 = originalOs2.ToArray();
            Write16(os2, 4, 400);
            Write16(os2, 6, 5);
            int selection = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62));
            Write16(os2, 62, (selection & ~0x0221) | 0x0040);
            tables[Os2Tag] = os2;

            int macStyle = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(44));
            Write16(head, 44, macStyle & ~0x0063);
            if (tables.TryGetValue(PostTag, out var originalPost) && originalPost.Length >= 8)
            {
                byte[] post = originalPost.ToArray();
                Write32(post, 4, 0);
                tables[PostTag] = post;
            }
        }
        tables[HeadTag] = head;

        int offset = 12 + tables.Count * 16;
        byte[] result = new byte[checked(offset + tables.Values.Sum(table => Align(table.Length)))];
        font.AsSpan(0, 4).CopyTo(result);
        WriteSearchFields(result, 4, tables.Count, 16, tables.Count);
        int entry = 12;
        int headOffset = 0;
        foreach (var (tag, table) in tables.OrderBy(pair => pair.Key))
        {
            table.Span.CopyTo(result.AsSpan(offset));
            int alignedLength = Align(table.Length);
            Write32(result, entry, tag);
            Write32(result, entry + 4, Checksum(result.AsSpan(offset, alignedLength)));
            Write32(result, entry + 8, (uint)offset);
            Write32(result, entry + 12, (uint)table.Length);
            if (tag == HeadTag)
                headOffset = offset;
            entry += 16;
            offset += alignedLength;
        }
        Write32(result, headOffset + 8, unchecked(0xB1B0AFBAu - Checksum(result)));
        return result;
    }

    private static byte[] BuildCmap(IReadOnlyDictionary<int, ushort> glyphs)
    {
        // Format 4 uses one delta segment per BMP code point plus the required U+FFFF terminator.
        int segments = glyphs.Count + 1;
        int length = 16 + 8 * segments;
        byte[] table = new byte[12 + length];
        Write16(table, 2, 1);
        Write16(table, 4, 3); // Windows Unicode BMP
        Write16(table, 6, 1);
        Write32(table, 8, 12);

        var format = table.AsSpan(12);
        Write16(format, 0, 4);
        Write16(format, 2, length);
        WriteSearchFields(format, 6, segments, 2, segments * 2);
        int i = 0;
        foreach (var (codePoint, glyph) in glyphs.OrderBy(pair => pair.Key))
            WriteSegment(format, segments, i++, codePoint, glyph);
        WriteSegment(format, segments, i, 0xFFFF, 0);
        return table;
    }

    private static void WriteSegment(Span<byte> format, int segments, int i, int codePoint, ushort glyph)
    {
        Write16(format, 14 + 2 * i, codePoint);
        Write16(format, 16 + 2 * segments + 2 * i, codePoint);
        Write16(format, 16 + 4 * segments + 2 * i, unchecked((ushort)(glyph - codePoint)));
    }

    private static void WriteSearchFields(Span<byte> buffer, int offset, int count, int unitSize, int countField)
    {
        int exponent = System.Numerics.BitOperations.Log2((uint)count);
        int searchRange = (1 << exponent) * unitSize;
        Write16(buffer, offset, countField);
        Write16(buffer, offset + 2, searchRange);
        Write16(buffer, offset + 4, exponent);
        Write16(buffer, offset + 6, count * unitSize - searchRange);
    }

    private static int Align(int length) => checked((length + 3) & ~3);

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        return sum;
    }

    private static void Write16(Span<byte> data, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(data[offset..], checked((ushort)value));

    private static void Write32(Span<byte> data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(data[offset..], value);
}
