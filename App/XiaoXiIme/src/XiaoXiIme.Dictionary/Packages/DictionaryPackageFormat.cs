using System.Text;
using System.Text.Json;

namespace XiaoXiIme.Dictionary;

internal static class DictionaryPackageFormat
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal const int ShardVersion = 1;
    internal const string ManifestFileName = "manifest.json";
    internal const string LexiconFileName = "lexicon.bin";
    internal const string ShapeFileName = "shapes.bin";
    internal const string SymbolsFileName = "symbols.bin";
    internal const string FullPinyinInputScheme = "fullPinyin";
    internal const string XiaoheDoublePinyinInputScheme = "xiaoheDoublePinyin";
    internal const int MaxManifestBytes = 1024 * 1024;
    internal const long MaxShardBytes = 256L * 1024 * 1024;
    internal const int MaxCandidates = 2_000_000;
    internal const int MaxCandidatesPerKey = 1024;
    internal const int MaxStringUtf8Bytes = 4096;

    internal static ReadOnlySpan<byte> LexiconMagic => "XXILEXCN"u8;
    internal static ReadOnlySpan<byte> ShapeMagic => "XXISHPKG"u8;
    internal static ReadOnlySpan<byte> SymbolsMagic => "XXISYM01"u8;

    internal static void WriteHeader(BinaryWriter writer, ReadOnlySpan<byte> magic)
    {
        writer.Write(magic);
        writer.Write(ShardVersion);
    }

    internal static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > MaxStringUtf8Bytes)
        {
            throw new InvalidDataException($"词库字段的 UTF-8 长度为 {bytes.Length} 字节，超过上限 {MaxStringUtf8Bytes} 字节。");
        }

        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    internal static string NormalizeInput(string input) => string.Join(' ',
        input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    internal static string NormalizeLookupKey(string input) =>
        string.Concat(input.Where(character => !char.IsWhiteSpace(character))).ToLowerInvariant();
}
