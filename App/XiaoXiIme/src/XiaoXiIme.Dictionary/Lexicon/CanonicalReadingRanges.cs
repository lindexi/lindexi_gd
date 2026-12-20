using System.Runtime.CompilerServices;

namespace XiaoXiIme.Dictionary;

/// <summary>Locates contiguous reading ranges without materializing phonetic postings.</summary>
public sealed class CanonicalReadingRanges
{
    private static readonly ConditionalWeakTable<IReadOnlyList<ImePhoneticEntry>, CanonicalReadingRanges> Cache = new();
    private readonly IReadOnlyList<ImePhoneticEntry> _entries;
    private readonly int[]? _order;

    private CanonicalReadingRanges(IReadOnlyList<ImePhoneticEntry> entries)
    {
        _entries = entries;
        for (var i = 1; i < entries.Count; i++)
        {
            if (string.CompareOrdinal(entries[i - 1].CanonicalReading, entries[i].CanonicalReading) > 0)
            {
                _order = Enumerable.Range(0, entries.Count)
                    .OrderBy(index => entries[index].CanonicalReading, StringComparer.Ordinal).ToArray();
                break;
            }
        }
    }

    /// <summary>Shares the canonical order across views of the same immutable entry list.</summary>
    public static CanonicalReadingRanges ForEntries(IReadOnlyList<ImePhoneticEntry> entries) =>
        Cache.GetValue(entries, static value => new(value));

    /// <summary>Returns each entry whose first syllable belongs to the supplied canonical set.</summary>
    public IEnumerable<int> FindStarts(IReadOnlySet<string> syllables)
    {
        foreach (var syllable in syllables)
        {
            var start = LowerBound(syllable);
            // A bare syllable sorts before the same syllable followed by a space. The
            // next code point after space excludes both before a longer syllable begins.
            var end = LowerBound(syllable + '!');
            for (var i = start; i < end; i++)
            {
                yield return EntryIndex(i);
            }
        }
    }

    /// <summary>Returns exact readings and, optionally, readings beginning with the supplied canonical prefix.</summary>
    public IEnumerable<int> Find(string reading, bool includePrefix)
    {
        for (var i = LowerBound(reading); i < _entries.Count; i++)
        {
            var index = EntryIndex(i);
            var value = _entries[index].CanonicalReading;
            if (value != reading && (!includePrefix || !value.StartsWith(reading, StringComparison.Ordinal)))
            {
                yield break;
            }

            yield return index;
        }
    }

    /// <summary>Checks whether a complete syllable sequence is the start of a longer reading.</summary>
    public bool HasContinuation(string reading)
    {
        var prefix = reading + ' ';
        var index = LowerBound(prefix);
        return index < _entries.Count && _entries[EntryIndex(index)].CanonicalReading.StartsWith(prefix, StringComparison.Ordinal);
    }

    private int EntryIndex(int index) => _order is null ? index : _order[index];

    private int LowerBound(string reading)
    {
        var start = 0;
        var end = _entries.Count;
        while (start < end)
        {
            var middle = start + (end - start) / 2;
            if (string.CompareOrdinal(_entries[EntryIndex(middle)].CanonicalReading, reading) < 0)
            {
                start = middle + 1;
            }
            else
            {
                end = middle;
            }
        }

        return start;
    }
}
