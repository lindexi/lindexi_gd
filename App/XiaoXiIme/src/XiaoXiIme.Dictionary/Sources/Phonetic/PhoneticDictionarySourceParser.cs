using System.Globalization;

namespace XiaoXiIme.Dictionary;

/// <summary>
/// Parses XiaoXiIme phonetic TSV source files into normalized entries.
/// </summary>
public static class PhoneticDictionarySourceParser
{
    public const int MaxLineLength = 16 * 1024;
    public const int MaxTextLength = 256;
    public const int MaxReadingLength = 512;

    /// <summary>
    /// Canonicalizes a phonetic reading into lowercase syllables separated by a single space.
    /// Concatenated pinyin tokens are split when they can be uniquely encoded as syllables.
    /// </summary>
    public static string CanonicalizeReading(string reading)
    {
        return PhoneticInputProjection.CanonicalizeReading(reading);
    }

    /// <summary>
    /// Normalizes a phonetic reading into a lowercase lookup key without whitespace.
    /// </summary>
    public static string NormalizeLookupKey(string reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return DictionaryPackageFormat.NormalizeLookupKey(reading);
    }

    /// <summary>
    /// Parses, normalizes, merges, and deterministically sorts phonetic source entries.
    /// </summary>
    public static IReadOnlyList<PhoneticDictionaryEntry> Parse(TextReader reader, string filePath)
        => ParseDocument(reader, filePath).Entries;

    /// <summary>
    /// Parses optional YAML metadata and normalized phonetic entries.
    /// </summary>
    public static DictionarySourceDocument<PhoneticDictionaryEntry> ParseDocument(TextReader reader, string filePath)
    {
        using var source = new DictionarySourceReader(reader, filePath);
        return new(source.Metadata, ParseEntries(source, filePath));
    }

    private static IReadOnlyList<PhoneticDictionaryEntry> ParseEntries(TextReader reader, string filePath)
    {
        ArgumentNullException.ThrowIfNull(reader);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException(nameof(filePath), nameof(filePath));
        }

        var entries = new Dictionary<(string Text, string Reading), int>();
        var lineNumber = 0;
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;

            if (line.Length > MaxLineLength)
            {
                throw CreateException(filePath, lineNumber, $"音码词库源文件的行长度超过上限 {MaxLineLength}。");
            }

            if (string.IsNullOrWhiteSpace
                    (line) || line.AsSpan().TrimStart().StartsWith(ImeDictionarySourceFormat.CommentMarker))
            {
                continue;
            }

            var columns = line.Split(ImeDictionarySourceFormat.ColumnSeparator);
            if (columns.Length != 3)
            {
                throw CreateException(filePath, lineNumber, "音码词条必须包含用制表符分隔的三列：文本、读音、词频。");
            }

            var text = columns[0].Trim();
            if (text.Length == 0)
            {
                throw CreateException(filePath, lineNumber, "音码词条的文本不能为空。");
            }

            if (text.Length > MaxTextLength)
            {
                throw CreateException(filePath, lineNumber, $"音码词条的文本长度超过上限 {MaxTextLength}。");
            }

            var reading = CanonicalizeReading(columns[1]);
            if (reading.Length == 0)
            {
                throw CreateException(filePath, lineNumber, "音码词条的读音不能为空。");
            }

            if (reading.Length > MaxReadingLength)
            {
                throw CreateException(filePath, lineNumber, $"音码词条的读音长度超过上限 {MaxReadingLength}。");
            }

            if (!IsValidReading(reading))
            {
                throw CreateException(filePath, lineNumber, "音码词条的读音只能包含小写英文字母和音节间的空格。");
            }

            if (!int.TryParse(columns[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var frequency))
            {
                throw CreateException(filePath, lineNumber, "音码词条的词频必须是非负的 32 位整数。");
            }

            var key = (text, reading);
            if (!entries.TryGetValue(key, out var existingFrequency) || frequency > existingFrequency)
            {
                entries[key] = frequency;
            }
        }

        return entries
            .Select(entry => new PhoneticDictionaryEntry(entry.Key.Text, entry.Key.Reading, entry.Value))
            .OrderBy(entry => entry.Reading, StringComparer.Ordinal)
            .ThenByDescending(entry => entry.Frequency)
            .ThenBy(entry => entry.Text, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Checks a space-separated canonical reading against the supported pinyin syllables.</summary>
    public static bool IsPinyinReading(string reading) => !string.IsNullOrWhiteSpace(reading) &&
        reading.Length <= MaxReadingLength && reading.Split(' ').All(PhoneticInputProjection.IsLegalSyllable);

    private static bool IsValidReading(string reading)
    {
        foreach (var character in reading)
        {
            if (character != ' ' && (character < 'a' || character > 'z'))
            {
                return false;
            }
        }

        return true;
    }

    private static PhoneticDictionarySourceException CreateException(string filePath, int lineNumber, string reason)
    {
        return new PhoneticDictionarySourceException(filePath, lineNumber, reason);
    }
}