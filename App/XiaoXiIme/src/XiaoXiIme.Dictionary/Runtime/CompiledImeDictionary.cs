using XiaoXiIme.Foundation;

namespace XiaoXiIme.Dictionary;

/// <summary>Queries shared canonical release data with an optional independent shape dictionary.</summary>
public sealed class CompiledImeDictionary : IImeDictionary, IShapeDictionary, ISymbolDictionary
{
    private readonly ImeLexicon _lexicon;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<ImeCandidate>> _symbols;
    private readonly CanonicalReadingRanges _readings;
    private readonly ILookup<string, ShapeDictionaryEntry> _shapes;
    private readonly CompiledImeDictionary? _shared;

    internal CompiledImeDictionary(ImeLexicon lexicon, IReadOnlyDictionary<string, IReadOnlyList<ImeCandidate>> symbols,
        CompiledImeDictionary? shared = null)
    {
        _lexicon = lexicon;
        _symbols = symbols;
        _readings = CanonicalReadingRanges.ForEntries(lexicon.Entries);
        _shapes = lexicon.ShapeEntries.ToLookup(entry => entry.Text, StringComparer.Ordinal);
        _shared = shared;
    }

    internal CompiledImeDictionary WithProjection(ImeProjectionDefinition projection, IReadOnlyList<ShapeDictionaryEntry> shapes) =>
        new(_lexicon with { Projection = projection, ShapeEntries = shapes }, _symbols, _shared ?? this);

    /// <summary>Gets the runtime projection identity; this value is not stored in the release package.</summary>
    public string InputScheme => ReferenceEquals(Projection, ImeProjectionDefinition.FullPinyin)
        ? DictionaryPackageLocations.FullPinyinInputScheme
        : ReferenceEquals(Projection, ImeProjectionDefinition.XiaoheDoublePinyin)
            ? DictionaryPackageLocations.XiaoheDoublePinyinInputScheme : Projection.Name;

    /// <inheritdoc />
    public ImeProjectionDefinition Projection => _lexicon.Projection;

    /// <inheritdoc />
    public ImeLexicon GetLexicon() => _lexicon;

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> Query(ImeDictionaryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query.Input) || query.MaxCount <= 0)
        {
            return [];
        }

        var input = DictionaryPackageFormat.NormalizeInput(query.Input);
        var matches = _readings.Find(input, query.MatchMode != ImeDictionaryMatchMode.Exact)
            .Select(index => Rank(_lexicon.Entries[index], input));
        return DictionaryCandidateRanking.Rank(matches, query.MaxCount);
    }

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> QueryByText(string text, int maxCount = 9) =>
        DictionaryCandidateRanking.RankReadings(_lexicon.Entries.Where(entry => entry.Text == text)
            .Select(entry => Rank(entry, entry.CanonicalReading)), maxCount);

    /// <inheritdoc />
    public IReadOnlyList<ShapeDictionaryEntry> QueryShape(string shapeCode, int maxCount = 9) =>
        string.IsNullOrWhiteSpace(shapeCode) ? [] : _lexicon.ShapeEntries.Where(entry =>
            entry.ShapeCode.StartsWith(shapeCode.Trim(), StringComparison.OrdinalIgnoreCase)).Take(maxCount).ToArray();

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> FilterByShape(IReadOnlyList<ImeCandidate> candidates, string shapeCode, int maxCount = 9)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (string.IsNullOrWhiteSpace(shapeCode))
        {
            return [];
        }

        var code = shapeCode.Trim();
        return candidates.Where(candidate => _shapes[candidate.Text].Any(entry =>
            entry.ShapeCode.StartsWith(code, StringComparison.OrdinalIgnoreCase))).Take(maxCount).ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<ImeCandidate> QuerySymbols(string input, int maxCount = 9) =>
        !string.IsNullOrWhiteSpace(input) && _symbols.TryGetValue(input.Trim().ToLowerInvariant(), out var candidates)
            ? candidates.Take(maxCount).ToArray() : [];

    private static DictionaryCandidate Rank(ImePhoneticEntry entry, string input) => new(entry.Text,
        entry.CanonicalReading, entry.BaseFrequency, entry.SourceKind, entry.CanonicalReading == input
            ? DictionaryCandidateMatchKind.Exact : DictionaryCandidateMatchKind.Prefix);
}
