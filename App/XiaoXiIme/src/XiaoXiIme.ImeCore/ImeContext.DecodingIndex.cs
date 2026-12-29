using System.Runtime.CompilerServices;
using XiaoXiIme.Dictionary;

namespace XiaoXiIme.ImeCore;

public sealed partial class ImeContext
{
    private DecodingIndex? _decodingIndex;
    private string _lastDecodeMetrics = "";
    private static readonly ConditionalWeakTable<ImeLexicon, Dictionary<int, DecodingIndex>> SharedIndexes = new();

    private static readonly ConditionalWeakTable<IReadOnlyList<ImePhoneticEntry>, Dictionary<int, DecodingIndex>>
        Topologies = new();

    /// <summary>Prepares a published dictionary on the owner's background worker.</summary>
    public static void PrepareLexicon(ImeLexicon lexicon, IReadOnlyList<ImeFuzzyRule> rules)
    {
        ArgumentNullException.ThrowIfNull(lexicon);
        ArgumentNullException.ThrowIfNull(rules);
        _ = GetDecodingIndex(lexicon, rules);
    }

    private static DecodingIndex GetDecodingIndex
        (ImeLexicon lexicon, IReadOnlyList<ImeFuzzyRule> rules, DecodingIndex? previous = null)
    {
        var indexes = SharedIndexes.GetValue(lexicon, _ => []);
        var mask = rules.Aggregate(0, (value, rule) => value | 1 << (int)rule);
        lock (indexes)
        {
            if (!indexes.TryGetValue(mask, out var index))
            {
                var topologies = Topologies.GetValue(lexicon.Entries, _ => []);
                lock (topologies)
                {
                    topologies.TryGetValue(mask, out var topology);
                    indexes.Add
                    (
                        mask,
                        index = new(lexicon, Array.AsReadOnly(rules.Distinct().Order().ToArray()), topology ?? previous)
                    );
                    topologies[mask] = index;
                }
            }

            return index;
        }
    }

    private sealed class DecodingIndex
    {
        internal ImeLexicon Lexicon { get; }
        internal IReadOnlyList<ImeFuzzyRule> Rules { get; }
        internal string[][] Syllables { get; }
        internal Dictionary<string, ImeProjectionEntry[]> Projections { get; }
        internal Dictionary<string, string[]> Shapes { get; }
        internal ImeLookupAlias[][] Aliases { get; }
        internal CanonicalReadingRanges Readings { get; }
        internal Dictionary<string, (string Syllable, ImeProjectionEntry Projection)[]> InputCodes { get; }
        internal Dictionary<char, (string Syllable, ImeProjectionEntry Projection)[]> InputPrefixes { get; }
        internal Dictionary<string, int[]> AliasStarts { get; }
        internal double LogFrequencyMass { get; }
        internal int InputWindow { get; }

        internal DecodingIndex(ImeLexicon lexicon, IReadOnlyList<ImeFuzzyRule> rules, DecodingIndex? previous)
        {
            Lexicon = lexicon;
            Rules = rules;
            LogFrequencyMass = lexicon.RankingLogFrequencyMass ?? Math.Log
                (1d + lexicon.Entries.Sum(e => 1d + Math.Max(0, EntryFrequency(e))));
            Readings = CanonicalReadingRanges.ForEntries(lexicon.Entries);
            InputWindow = Math.Max(2, lexicon.Projection.Entries.Select(entry => entry.Input.Length)
                .Concat(lexicon.LookupAliases.Select(alias => alias.Input.Length)).DefaultIfEmpty().Max());
            if (previous is not null && ReferenceEquals(lexicon.Entries, previous.Lexicon.Entries) &&
                ReferenceEquals(lexicon.Projection, previous.Lexicon.Projection) &&
                ReferenceEquals(lexicon.ShapeEntries, previous.Lexicon.ShapeEntries) &&
                ReferenceEquals(lexicon.LookupAliases, previous.Lexicon.LookupAliases) && rules.SequenceEqual
                    (previous.Rules))
            {
                Projections = previous.Projections;
                Shapes = previous.Shapes;
                InputCodes = previous.InputCodes;
                InputPrefixes = previous.InputPrefixes;
                AliasStarts = previous.AliasStarts;
                Syllables = previous.Syllables;
                Aliases = previous.Aliases;
                return;
            }

            // Legacy dictionary implementations may still replace entries when only ranking changes.
            if (previous is not null && ReferenceEquals(lexicon.Projection, previous.Lexicon.Projection) &&
                ReferenceEquals(lexicon.ShapeEntries, previous.Lexicon.ShapeEntries) &&
                ReferenceEquals(lexicon.LookupAliases, previous.Lexicon.LookupAliases) &&
                rules.SequenceEqual(previous.Rules) && lexicon.Entries.Count == previous.Lexicon.Entries.Count &&
                lexicon.Entries.Select
                ((entry, i) => entry.Text == previous.Lexicon.Entries[i].Text &&
                               entry.CanonicalReading == previous.Lexicon.Entries[i].CanonicalReading
                ).All(matches => matches))
            {
                Projections = previous.Projections;
                Shapes = previous.Shapes;
                InputCodes = previous.InputCodes;
                InputPrefixes = previous.InputPrefixes;
                AliasStarts = previous.AliasStarts;
                Syllables = previous.Syllables;
                Aliases = previous.Aliases;

                return;
            }

            Syllables = new string[lexicon.Entries.Count][];
            var unique = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < lexicon.Entries.Count; i++)
            {
                var reading = lexicon.Entries[i].CanonicalReading;
                if (i > 0 && reading == lexicon.Entries[i - 1].CanonicalReading)
                {
                    Syllables[i] = Syllables[i - 1];
                    continue;
                }
                Syllables[i] = reading.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                unique.UnionWith(Syllables[i]);
            }
            var registered = lexicon.Projection.Entries.Select(p => p.Initial + p.Final).ToHashSet
                (StringComparer.Ordinal);
            foreach (var syllable in unique)
            foreach (var alias in ComponentAliases(syllable, rules))
            {
                if (!registered.Contains(alias))
                {
                    throw new NotSupportedException();
                }
            }

            var projectionOrder = lexicon.Projection.Entries.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
            var byComponent = lexicon.Projection.Entries.ToLookup(p => p.Initial + p.Final, StringComparer.Ordinal);
            Projections = unique.ToDictionary
            (
                s => s,
                s => ComponentAliases(s, rules).SelectMany(a => byComponent[a]).ToHashSet()
                    .OrderBy(p => projectionOrder[p]).ToArray(), StringComparer.Ordinal
            );
            var projectedSyllables = Projections.SelectMany(pair => pair.Value.Select(p => (Syllable: pair.Key, Projection: p))).ToArray();
            InputCodes = projectedSyllables.GroupBy(item => item.Projection.Input, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            InputPrefixes = projectedSyllables.Where(item => item.Projection.Input.Length > 1)
                .GroupBy(item => item.Projection.Input[0]).ToDictionary(group => group.Key, group => group.ToArray());

            Shapes = (IsFullPinyin(lexicon.Projection) ? [] : lexicon.ShapeEntries).GroupBy(s => s.Text, StringComparer.Ordinal).ToDictionary
            (
                g => g.Key,
                g => g.Select(s => s.ShapeCode).Distinct().ToArray(), StringComparer.Ordinal
            );
            Aliases = new ImeLookupAlias[lexicon.Entries.Count][];
            Array.Fill(Aliases, Array.Empty<ImeLookupAlias>());
            if (lexicon.LookupAliases.Count == 0)
            {
                AliasStarts = [];
                return;
            }
            foreach (var group in lexicon.LookupAliases.GroupBy(a => (a.Text, a.CanonicalReading)))
            {
                foreach (var index in Readings.Find(group.Key.CanonicalReading, false))
                {
                    if (lexicon.Entries[index].Text == group.Key.Text)
                    {
                        Aliases[index] = group.ToArray();
                    }
                }
            }
            AliasStarts = Aliases.SelectMany((aliases, index) => aliases.Select(alias => (alias.Input, index)))
                .GroupBy(item => item.Input, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(item => item.index).Distinct().ToArray(), StringComparer.Ordinal);
        }

        internal string[] CharacterShapes(string text) => Shapes.GetValueOrDefault(text) ?? [];
    }
}