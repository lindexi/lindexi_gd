using System.IO;
using System.Runtime.InteropServices;

namespace FontCoverageViewer;

internal static unsafe class DirectWriteFont
{
    private const int InsufficientBuffer = unchecked((int)0x8007007A);
    private static readonly Guid FactoryId = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
    private static readonly Guid FontFace1Id = new("a71efdb4-9fdb-4838-ad90-cfc3be8c3daf");

    internal static IReadOnlyList<UnicodeRange> ReadUnicodeRanges(string path) => WithFontFace(path, ReadRanges);

    internal static ushort[] ReadGlyphIndices(string path, uint[] codePoints) => WithFontFace(path, face =>
    {
        var getGlyphs = (delegate* unmanaged[Stdcall]<nint, uint*, uint, ushort*, int>)VTable(face)[11];
        var indices = new ushort[codePoints.Length];
        fixed (uint* points = codePoints)
        fixed (ushort* glyphs = indices)
            Check(getGlyphs(face, points, (uint)codePoints.Length, glyphs));
        return indices;
    });

    private static T WithFontFace<T>(string path, Func<nint, T> read)
    {
        nint factory = 0, file = 0, face = 0;
        try
        {
            const int isolatedFactory = 1;
            Check(DWriteCreateFactory(isolatedFactory, in FactoryId, out factory));

            // Slot numbers include the three IUnknown methods.
            var createFile = (delegate* unmanaged[Stdcall]<nint, char*, nint, nint*, int>)VTable(factory)[7];
            fixed (char* filePath = path)
                Check(createFile(factory, filePath, 0, &file));

            var analyze = (delegate* unmanaged[Stdcall]<nint, int*, int*, int*, uint*, int>)VTable(file)[5];
            int supported, fileType, faceType;
            uint faceCount;
            Check(analyze(file, &supported, &fileType, &faceType, &faceCount));
            if (supported == 0 || faceCount != 1)
                throw new InvalidDataException("请选择包含单个字体面的 TrueType 字体文件。");

            var createFace = (delegate* unmanaged[Stdcall]<nint, int, uint, nint*, uint, int, nint*, int>)VTable(factory)[9];
            Check(createFace(factory, faceType, 1, &file, 0, 0, &face));
            return read(face);
        }
        finally
        {
            Release(face);
            Release(file);
            Release(factory);
        }
    }

    private static IReadOnlyList<UnicodeRange> ReadRanges(nint face)
    {
        nint face1 = 0;
        try
        {
            var queryInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)VTable(face)[0];
            var face1Id = FontFace1Id;
            Check(queryInterface(face, &face1Id, &face1));

            var getRanges = (delegate* unmanaged[Stdcall]<nint, uint, UnicodeRange*, uint*, int>)VTable(face1)[21];
            uint count;
            int result = getRanges(face1, 0, null, &count);
            if (result != InsufficientBuffer)
                Check(result);
            if (count == 0)
                return [];

            var ranges = new UnicodeRange[checked((int)count)];
            fixed (UnicodeRange* buffer = ranges)
                Check(getRanges(face1, count, buffer, &count));

            return Normalize(ranges.AsSpan(0, (int)count));
        }
        finally
        {
            Release(face1);
        }
    }

    private static List<UnicodeRange> Normalize(ReadOnlySpan<UnicodeRange> ranges)
    {
        var scalarRanges = new List<UnicodeRange>(ranges.Length);
        foreach (var range in ranges)
        {
            if (range.First > range.Last)
                continue;
            if (range.First <= 0xD7FF)
                scalarRanges.Add(new UnicodeRange(range.First, Math.Min(range.Last, 0xD7FFu)));
            if (range.Last >= 0xE000 && range.First <= 0x10FFFF)
                scalarRanges.Add(new UnicodeRange(Math.Max(range.First, 0xE000u), Math.Min(range.Last, 0x10FFFFu)));
        }

        scalarRanges.Sort(static (left, right) => left.First.CompareTo(right.First));
        var merged = new List<UnicodeRange>(scalarRanges.Count);
        foreach (var range in scalarRanges)
        {
            if (merged.Count > 0 && range.First <= merged[^1].Last + 1)
                merged[^1] = new UnicodeRange(merged[^1].First, Math.Max(merged[^1].Last, range.Last));
            else
                merged.Add(range);
        }
        return merged;
    }

    private static nint* VTable(nint instance) => *(nint**)instance;

    private static void Release(nint instance)
    {
        if (instance != 0)
            ((delegate* unmanaged[Stdcall]<nint, uint>)VTable(instance)[2])(instance);
    }

    private static void Check(int result)
    {
        if (result < 0)
            throw new COMException(Marshal.GetExceptionForHR(result, new IntPtr(-1))?.Message, result);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(int factoryType, in Guid interfaceId, out nint factory);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct UnicodeRange(uint first, uint last)
{
    internal readonly uint First = first;
    internal readonly uint Last = last;
}
