using XiaoXiIme.Foundation;

namespace XiaoXiIme.Dictionary;

public sealed class InMemoryImeDictionary : IImeDictionary, IShapeDictionary
{
    private readonly ImeLexicon? _lexicon;

    /// <summary>Creates a dictionary from complete canonical phonetic and shape data.</summary>
    public InMemoryImeDictionary(ImeLexicon lexicon)
        : this(CreateCandidates(lexicon))
    {
        _lexicon = lexicon with
        {
            Entries = Array.AsReadOnly
            (
                lexicon.Entries.GroupBy(e => (e.Text, e.CanonicalReading))
                    .Select(g => g.OrderBy(e => e.SourceKind).ThenByDescending(e => e.BaseFrequency).First()).ToArray()
            ),
            ShapeEntries = Array.AsReadOnly(lexicon.ShapeEntries.DistinctBy(e => (e.Text, e.ShapeCode)).ToArray()),
            LookupAliases = Array.AsReadOnly(lexicon.LookupAliases.ToArray()),
        };
    }

    private static IEnumerable<ImeCandidate> CreateCandidates(ImeLexicon lexicon)
    {
        ImeLexiconValidator.Validate(lexicon);
        return lexicon.Entries.Select(e => new ImeCandidate(e.Text, e.CanonicalReading, e.BaseFrequency));
    }

    /// <inheritdoc />
    public ImeProjectionDefinition? Projection => _lexicon?.Projection;

    /// <inheritdoc />
    public ImeLexicon GetLexicon() => _lexicon ?? throw new NotSupportedException();

    /// <inheritdoc />
    public IReadOnlyList<ShapeDictionaryEntry> QueryShape(string shapeCode, int maxCount = 9)
    {
        ArgumentNullException.ThrowIfNull(shapeCode);
        return (_lexicon?.ShapeEntries ?? []).Where
                (e => e.ShapeCode.StartsWith(shapeCode.ToLowerInvariant(), StringComparison.Ordinal))
            .Take(Math.Max(0, maxCount)).ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> FilterByShape
        (IReadOnlyList<ImeCandidate> candidates, string shapeCode, int maxCount = 9)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(shapeCode);
        return candidates.Where
                (c => QueryShape(shapeCode, int.MaxValue).Any(s => c.Text.Contains(s.Text, StringComparison.Ordinal)))
            .Take(Math.Max(0, maxCount)).ToArray();
    }

    private readonly (string Reading, ImeCandidate Candidate)[] _entries;

    /// <summary>Creates a lookup-only dictionary. Engine use requires the canonical ImeLexicon constructor.</summary>
    public InMemoryImeDictionary(IEnumerable<ImeCandidate> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _entries = entries
            .Where
            (candidate => !string.IsNullOrWhiteSpace(candidate.Reading) &&
                          !string.IsNullOrWhiteSpace(candidate.Text)
            )
            .Select(candidate => (DictionaryPackageFormat.NormalizeLookupKey(candidate.Reading), candidate)).ToArray();
    }

    public static InMemoryImeDictionary CreateDefault() => CreateMinimalFallback();

    /// <summary>
    /// Creates the small built-in dictionary used only when the production dictionary is unavailable.
    /// </summary>
    public static InMemoryImeDictionary CreateMinimalFallback() => new
    (
        new ImeLexicon
        (
            [
                new("你", "ni", 100),
                new("呢", "ni", 60),
                new("好", "hao", 100),
                new("号", "hao", 60),
                new("小希", "xiao xi", 100),
                new("输入法", "shu ru fa", 100),
            ], [], ImeProjectionDefinition.FullPinyin, 1
        )
    );

    public IReadOnlyList<ImeCandidate> Query(string reading, int maxCount = 9)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return Query(new ImeDictionaryQuery(reading, maxCount));
    }

    public IReadOnlyList<ImeCandidate> Query(ImeDictionaryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (string.IsNullOrWhiteSpace(query.Input) || query.MaxCount <= 0)
        {
            return [];
        }

        if (_lexicon is { } lexicon)
        {
            var reading = DictionaryPackageFormat.NormalizeInput(query.Input);
            var matches = CanonicalReadingRanges.ForEntries(lexicon.Entries)
                .Find(reading, query.MatchMode == ImeDictionaryMatchMode.ExactAndPrefix)
                .Select(index => lexicon.Entries[index])
                .Select(entry => new DictionaryCandidate(entry.Text, entry.CanonicalReading, entry.BaseFrequency,
                    entry.SourceKind, entry.CanonicalReading == reading ? DictionaryCandidateMatchKind.Exact
                        : DictionaryCandidateMatchKind.Prefix, entry.UserFrequency));
            return DictionaryCandidateRanking.Rank(matches, query.MaxCount);
        }

        // Lookup-only dictionaries and persisted user keys retain their existing compact spelling.
        var input = DictionaryPackageFormat.NormalizeLookupKey(query.Input);
        var ranked = _entries.Where(entry => entry.Reading == input ||
            query.MatchMode == ImeDictionaryMatchMode.ExactAndPrefix && entry.Reading.StartsWith(input, StringComparison.Ordinal))
            .Select(entry => ToRanked(entry.Candidate, entry.Reading == input
                ? DictionaryCandidateMatchKind.Exact : DictionaryCandidateMatchKind.Prefix));
        return DictionaryCandidateRanking.Rank(ranked, query.MaxCount);
    }

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> QueryByText(string text, int maxCount = 9)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text) || maxCount <= 0)
        {
            return [];
        }

        var ranked = _entries.Select(entry => entry.Candidate)
            .Where(candidate => string.Equals(candidate.Text, text, StringComparison.Ordinal))
            .Select(candidate => ToRanked(candidate, DictionaryCandidateMatchKind.Exact));
        return DictionaryCandidateRanking.RankReadings(ranked, maxCount);
    }

    private static DictionaryCandidate ToRanked(ImeCandidate candidate, DictionaryCandidateMatchKind matchKind)
    {
        return new DictionaryCandidate
        (
            candidate.Text,
            candidate.Reading,
            candidate.Score,
            DictionaryCandidateSourceKind.Fallback,
            matchKind
        );
    }
}