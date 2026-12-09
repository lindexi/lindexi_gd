using System.IO;
using System.Text;

namespace FontCoverageViewer;

internal static class Gb2312Repertoire
{
    internal static uint[] Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var characters = new HashSet<int>();
        Span<byte> pair = stackalloc byte[2];
        Span<char> decoded = stackalloc char[1];

        // Code page 936 also accepts GBK extensions; only decode the two assigned GB2312 Han ranges.
        for (int lead = 0xB0; lead <= 0xF7; lead++)
        {
            pair[0] = (byte)lead;
            int lastTrail = lead == 0xD7 ? 0xF9 : 0xFE;
            for (int trail = 0xA1; trail <= lastTrail; trail++)
            {
                pair[1] = (byte)trail;
                encoding.GetChars(pair, decoded);
                characters.Add(decoded[0]);
            }
        }

        if (characters.Count != 6763)
            throw new InvalidDataException("GB2312 一级、二级汉字表生成失败。");

        characters.UnionWith(Enumerable.Range(0x20, 0x7F - 0x20));
        foreach (char punctuation in "　、。·…—–‘’“”〈〉《》「」『』【】〔〕（）［］｛｝，．；：？！－～﹏￥")
            characters.Add(punctuation);
        return characters.Order().Select(codePoint => (uint)codePoint).ToArray();
    }
}
