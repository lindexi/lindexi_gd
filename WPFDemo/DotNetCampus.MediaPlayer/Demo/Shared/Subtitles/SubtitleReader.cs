using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MediaPlayerDemo.Subtitles;

internal sealed record Cue(TimeSpan Start, TimeSpan End, string Text);

internal static class SubtitleReader
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Utf16Le = new UnicodeEncoding(false, false, true);
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, false, true);

    internal static async Task<IReadOnlyList<Cue>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Trace.WriteLine($"[SubtitleReader][Load] Path={path}");
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var text = Decode(bytes);
        return new SubtitleParser(text, Path.GetExtension(path), cancellationToken).Parse();
    }

    internal static IReadOnlyList<Cue> Parse(string text, string extension)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(extension);
        return new SubtitleParser(text, extension, CancellationToken.None).Parse();
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
        {
            return Utf8.GetString(bytes[3..]);
        }

        if (bytes.StartsWith(Encoding.Unicode.Preamble))
        {
            return Utf16Le.GetString(bytes[2..]);
        }

        if (bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            return Utf16Be.GetString(bytes[2..]);
        }

        // Even without a BOM, the ASCII timeline contains alternating zero bytes in UTF-16.
        var evenZeros = 0;
        var oddZeros = 0;
        for (var i = 0; i + 1 < Math.Min(bytes.Length, 4096); i += 2)
        {
            if (bytes[i] == 0)
            {
                evenZeros++;
            }

            if (bytes[i + 1] == 0)
            {
                oddZeros++;
            }
        }

        if (oddZeros >= 4 && oddZeros > evenZeros * 3)
        {
            return Utf16Le.GetString(bytes);
        }

        if (evenZeros >= 4 && evenZeros > oddZeros * 3)
        {
            return Utf16Be.GetString(bytes);
        }

        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return Utf8.GetString(bytes);
        }

        var gb18030 = CodePagesEncodingProvider.Instance.GetEncoding
                      (
                          54936,
                          EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback
                      )
                      ?? throw new NotSupportedException("GB18030");
        return gb18030.GetString(bytes);
    }
}
