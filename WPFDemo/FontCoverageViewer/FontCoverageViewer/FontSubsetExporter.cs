using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FontCoverageViewer;

internal static unsafe class FontSubsetExporter
{
    private const ushort SubsetGlyphList = 0x0001 | 0x0008;
    private const ushort WorkingFont = 0;
    private const ushort RestrictedEmbeddingFlags = 0x0002 | 0x0100 | 0x0200;

    internal static SubsetResult Export(string sourcePath, string destinationPath)
    {
        using var sourceStream = File.OpenRead(sourcePath);
        byte[] source = new byte[checked((int)sourceStream.Length)];
        sourceStream.ReadExactly(source);
        var tables = TrueTypeCharacterMap.ReadTables(source);
        string extension = TrueTypeCharacterMap.GetExtension(source);
        if (!string.Equals(Path.GetExtension(destinationPath), extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"请使用 {extension} 扩展名保存此字体子集。");
        bool isVariable = tables.TryGetValue(TrueTypeCharacterMap.FvarTag, out var fvar);
        bool useHarfBuzz = isVariable || extension == ".otf";
        if (!tables.TryGetValue(TrueTypeCharacterMap.Os2Tag, out var os2) || os2.Length < 10)
            throw new InvalidDataException("字体缺少有效的 OS/2 表，无法检查裁剪权限。");
        if ((BinaryPrimitives.ReadUInt16BigEndian(os2.Span[8..]) & RestrictedEmbeddingFlags) != 0)
            throw new InvalidDataException("字体的嵌入权限标记禁止裁剪或限制使用轮廓，无法导出子集。");

        var requested = Gb2312Repertoire.Create();
        var sourceIndices = DirectWriteFont.ReadGlyphIndices(sourcePath, requested);
        var keep = new List<uint>();
        var missing = new List<int>();
        HashSet<ushort>? glyphIds = useHarfBuzz ? null : [0];
        for (int i = 0; i < requested.Length; i++)
        {
            if (sourceIndices[i] != 0)
            {
                keep.Add(requested[i]);
                glyphIds?.Add(sourceIndices[i]);
            }
            else
                missing.Add((int)requested[i]);
        }
        if (keep.Count == 0)
            throw new InvalidDataException("原字体不包含此预设中的任何字符。");

        byte[] subset = glyphIds is not null
            ? CreateSubset(source, glyphIds.Order().ToArray())
            : VariableFontSubset.Create(source, keep, isVariable ? VariableFontSubset.ReadRegularAxes(fvar.Span, os2.Span) : []);
        string directory = Path.GetDirectoryName(destinationPath) ?? throw new ArgumentException("需要完整的保存路径。", nameof(destinationPath));
        string stagingPath = Path.Combine(directory, $".{Guid.NewGuid():N}{extension}");
        string verifiedPath = Path.Combine(directory, $".{Guid.NewGuid():N}{extension}");
        try
        {
            WriteNewFile(stagingPath, subset);
            var subsetIndices = DirectWriteFont.ReadGlyphIndices(stagingPath, keep.ToArray());
            var mappings = new Dictionary<int, ushort>(keep.Count);
            for (int i = 0; i < keep.Count; i++)
            {
                if (subsetIndices[i] == 0)
                    throw new InvalidDataException($"裁剪引擎未保留 U+{keep[i]:X4}，未保存子集。");
                mappings.Add((int)keep[i], subsetIndices[i]);
            }

            byte[] verifiedFont = TrueTypeCharacterMap.KeepOnly(subset, mappings, isVariable);
            WriteNewFile(verifiedPath, verifiedFont);
            VerifyCoverage(verifiedPath, mappings);
            File.Move(verifiedPath, destinationPath);
            return new SubsetResult(keep.Count, missing, source.Length, verifiedFont.Length);
        }
        finally
        {
            File.Delete(stagingPath);
            File.Delete(verifiedPath);
        }
    }

    private static void WriteNewFile(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    private static void VerifyCoverage(string path, IReadOnlyDictionary<int, ushort> mappings)
    {
        var ranges = DirectWriteFont.ReadUnicodeRanges(path);
        int count = 0;
        foreach (var range in ranges)
        {
            for (uint codePoint = range.First; codePoint <= range.Last; codePoint++)
            {
                if (!mappings.ContainsKey((int)codePoint))
                    throw new InvalidDataException($"导出校验发现预设外的字符 U+{codePoint:X4}，未保存子集。");
                count++;
            }
        }

        if (count != mappings.Count)
            throw new InvalidDataException("导出字体的字符范围与预期不一致，未保存子集。");
    }

    private static byte[] CreateSubset(byte[] source, ushort[] glyphs)
    {
        byte* output = null;
        try
        {
            fixed (byte* sourceBuffer = source)
            fixed (ushort* keep = glyphs)
            {
                uint status = CreateFontPackage(sourceBuffer, (uint)source.Length, &output, out uint capacity,
                    out uint written, SubsetGlyphList, 0, WorkingFont, 0, 3, 1, keep, checked((ushort)glyphs.Length),
                    &Allocate, &Reallocate, &Free, null);
                if (status != 0 || output == null || written == 0 || written > capacity || written > int.MaxValue)
                    throw new InvalidDataException($"Windows 字体裁剪失败（FontSub 状态码：{status}）。");
                return new ReadOnlySpan<byte>(output, (int)written).ToArray();
            }
        }
        finally
        {
            NativeMemory.Free(output);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* Allocate(nuint size)
    {
        try { return NativeMemory.Alloc(size); }
        catch (OutOfMemoryException) { return null; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* Reallocate(void* buffer, nuint size)
    {
        try { return NativeMemory.Realloc(buffer, size); }
        catch (OutOfMemoryException) { return null; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Free(void* buffer) => NativeMemory.Free(buffer);

    [DllImport("FontSub.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CreateFontPackage(byte* source, uint sourceSize, byte** output, out uint capacity,
        out uint written, ushort flags, ushort faceIndex, ushort format, ushort language, ushort platform,
        ushort encoding, ushort* keep, ushort keepCount, delegate* unmanaged[Cdecl]<nuint, void*> allocate,
        delegate* unmanaged[Cdecl]<void*, nuint, void*> reallocate, delegate* unmanaged[Cdecl]<void*, void> free,
        void* reserved);
}

internal sealed record SubsetResult(int KeptCount, IReadOnlyList<int> Missing, int SourceBytes, int OutputBytes);
