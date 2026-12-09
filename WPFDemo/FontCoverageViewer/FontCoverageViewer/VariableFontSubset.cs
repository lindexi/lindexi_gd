using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace FontCoverageViewer;

internal static unsafe class VariableFontSubset
{
    private const string HarfBuzz = "libHarfBuzzSharp.dll";
    private const DllImportSearchPath SearchPath = DllImportSearchPath.SafeDirectories;
    private const CallingConvention Convention = CallingConvention.Cdecl;

    internal static byte[] Create(byte[] source, ReadOnlySpan<byte> fvar, ReadOnlySpan<byte> os2, List<uint> keep)
    {
        var axes = ReadRegularAxes(fvar, os2);
        nint blob = 0, face = 0, input = 0, outputFace = 0, outputBlob = 0;
        try
        {
            const int duplicate = 0;
            fixed (byte* data = source)
                blob = hb_blob_create(data, (uint)source.Length, duplicate, 0, 0);
            face = hb_face_create(blob, 0);
            input = hb_subset_input_create_or_fail();
            if (input == 0 || face == 0)
                throw new InvalidDataException("无法初始化可变字体裁剪。");

            foreach (var (tag, value) in axes)
            {
                if (hb_subset_input_pin_axis_location(input, face, tag, value) == 0)
                    throw new InvalidDataException("HarfBuzz 无法固定字体的可变轴。");
            }

            nint unicodeSet = hb_subset_input_unicode_set(input);
            hb_set_clear(unicodeSet);
            foreach (uint codePoint in keep)
                hb_set_add(unicodeSet, codePoint);

            // Instancing and Unicode subsetting can be performed in one HarfBuzz pass.
            outputFace = hb_subset_or_fail(face, input);
            if (outputFace == 0)
                throw new InvalidDataException("HarfBuzz 无法生成 Normal Regular 字体子集。");
            outputBlob = hb_face_reference_blob(outputFace);
            byte* result = hb_blob_get_data(outputBlob, out uint length);
            if (result == null || length == 0 || length > int.MaxValue)
                throw new InvalidDataException("HarfBuzz 返回了无效的字体子集。");
            return new ReadOnlySpan<byte>(result, (int)length).ToArray();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new NotSupportedException("无法加载 NuGet 提供的 HarfBuzz 裁剪库。请重新还原项目或重新发布与当前 Windows 架构匹配的应用。", ex);
        }
        finally
        {
            if (outputBlob != 0) hb_blob_destroy(outputBlob);
            if (outputFace != 0) hb_face_destroy(outputFace);
            if (input != 0) hb_subset_input_destroy(input);
            if (face != 0) hb_face_destroy(face);
            if (blob != 0) hb_blob_destroy(blob);
        }
    }

    internal static Dictionary<uint, float> ReadRegularAxes(ReadOnlySpan<byte> fvar, ReadOnlySpan<byte> os2)
    {
        const uint weight = 0x77676874; // wght
        const uint width = 0x77647468; // wdth
        const uint italic = 0x6974616C; // ital
        const uint slant = 0x736C6E74; // slnt
        if (fvar.Length < 16 || os2.Length < 64 || BinaryPrimitives.ReadUInt32BigEndian(fvar) != 0x00010000)
            throw new InvalidDataException("可变字体缺少有效的 fvar 或 OS/2 表。");
        int offset = BinaryPrimitives.ReadUInt16BigEndian(fvar[4..]);
        int count = BinaryPrimitives.ReadUInt16BigEndian(fvar[8..]);
        int size = BinaryPrimitives.ReadUInt16BigEndian(fvar[10..]);
        if (offset < 16 || count == 0 || size < 20 || offset + (long)count * size > fvar.Length)
            throw new InvalidDataException("可变字体的轴记录不完整。");

        var axes = new Dictionary<uint, float>(count);
        for (int i = 0; i < count; i++)
        {
            var record = fvar.Slice(offset + i * size, size);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(record);
            double min = ReadFixed(record[4..]);
            double defaultValue = ReadFixed(record[8..]);
            double max = ReadFixed(record[12..]);
            double value = tag switch { weight => 400, width => 100, italic or slant => 0, _ => defaultValue };
            if (min > defaultValue || defaultValue > max || !axes.TryAdd(tag, (float)value))
                throw new InvalidDataException("可变字体的轴定义无效。");
            if (value < min || value > max)
                throw new InvalidDataException("此字体的轴范围不包含 Normal Regular，未导出其他样式。");
        }

        ushort selection = BinaryPrimitives.ReadUInt16BigEndian(os2[62..]);
        if ((!axes.ContainsKey(weight) && BinaryPrimitives.ReadUInt16BigEndian(os2[4..]) != 400) ||
            (!axes.ContainsKey(width) && BinaryPrimitives.ReadUInt16BigEndian(os2[6..]) != 5) ||
            (!axes.ContainsKey(italic) && !axes.ContainsKey(slant) && (selection & 0x0201) != 0))
            throw new InvalidDataException("此字体的固定属性不符合 Normal Regular，未导出其他样式。");
        return axes;
    }

    private static double ReadFixed(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32BigEndian(data) / 65536.0;

    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_blob_create(byte* data, uint length, int mode, nint userData, nint destroy);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern void hb_blob_destroy(nint blob);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern byte* hb_blob_get_data(nint blob, out uint length);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_face_create(nint blob, uint index);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern void hb_face_destroy(nint face);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_face_reference_blob(nint face);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern void hb_set_clear(nint set);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern void hb_set_add(nint set, uint codePoint);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_subset_input_create_or_fail();
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern void hb_subset_input_destroy(nint input);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern int hb_subset_input_pin_axis_location(nint input, nint face, uint axis, float value);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_subset_input_unicode_set(nint input);
    [DllImport(HarfBuzz, CallingConvention = Convention, ExactSpelling = true), DefaultDllImportSearchPaths(SearchPath)]
    private static extern nint hb_subset_or_fail(nint face, nint input);
}
