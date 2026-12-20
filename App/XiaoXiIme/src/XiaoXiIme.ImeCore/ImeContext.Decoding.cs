using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

public sealed partial class ImeContext
{
    private static bool IsFullPinyin(ImeProjectionDefinition projection) =>
        string.Equals(projection.Name, ImeProjectionDefinition.FullPinyin.Name, StringComparison.OrdinalIgnoreCase);

    private static bool SupportsSyllableSeparator(ImeProjectionDefinition projection) =>
        IsFullPinyin(projection) || projection.SupportsInitialShorthand;

    private sealed record DecodedPath
    (
        string Text,
        string Reading,
        int Frequency,
        int Source,
        ImeInterpretation Path,
        int Missing,
        double Weight
    );

    private List<ImeConversionCandidate> _decodedCandidates = [];
    private List<ImeConversionCandidate> _displayedCandidates = [];
    private ImeLexicon? _displayedLexicon;
    private string? _decodedInput;
    private ImeLexicon? _decodedLexicon;
    private ImeInputOptions? _decodedOptions;
    private IReadOnlyList<ImeFuzzyRule>? _decodedRules;
    private long _decodedRevision = -1;
    private Dictionary<string, List<ImeProjectionEntry>>?[] _phoneticBranches = [];
    private int[]?[] _readingStarts = [];
    private Dictionary<(int Position, string Reading), ReadingTransition[]> _readingTransitions = [];

    private readonly record struct ReadingTransition(string Reading, int Length, bool Incomplete);

    private List<ImeConversionCandidate> Decode(string input)
    {
        var lexicon = _dictionary is UserDictionary { IsBackgroundPublicationEnabled: true }
            ? _displayedLexicon ?? _dictionary.GetLexicon()
            : _dictionary.GetLexicon();
        var rules = _options.FuzzyRules;
        if (_decodedInput == input && ReferenceEquals(_decodedLexicon, lexicon) &&
            ReferenceEquals(_decodedOptions, _options) && ReferenceEquals(_decodedRules, rules) &&
            _decodedRevision == _revision)
        {
            return _decodedCandidates;
        }

        var options = _options;
        var fullPinyin = IsFullPinyin(lexicon.Projection);
        var useShape = !fullPinyin && lexicon.ShapeEntries.Count > 0;
        _decodingIndex = GetDecodingIndex(lexicon, rules, _decodingIndex);
        var indexData = _decodingIndex;
        var separated = SupportsSyllableSeparator(lexicon.Projection);
        var layoutProjection = lexicon.Projection;
        var shorthand = layoutProjection.SupportsInitialShorthand;
        var completeSyllables = shorthand ? new bool[input.Length] : [];
        if (shorthand)
        {
            for (var position = 0; position + 1 < input.Length; position++)
            {
                var code = input.Substring(position, 2).ToLowerInvariant();
                completeSyllables[position] = layoutProjection.IsCompleteSyllableCode(code) &&
                                              Matches(position, code, false);
            }
        }

        var edges = new Dictionary<int, List<DecodedPath>>();
        long entryVisits = 0, syllableVisits = 0, readingTransitionBuilds = 0, readingTransitionReuses = 0;

        var phonetics = new Dictionary<string, List<ImeProjectionEntry>>?[input.Length];
        var readingStarts = new int[]?[input.Length];
        var readingTransitions = new Dictionary<(int Position, string Reading), ReadingTransition[]>();
        var stableLength = 0;
        if (_decodedInput is { } previousInput && ReferenceEquals(_decodedLexicon, lexicon) &&
            ReferenceEquals(_decodedOptions, options) && ReferenceEquals(_decodedRules, rules))
        {
            var commonLength = 0;
            while (commonLength < Math.Min(previousInput.Length, input.Length) && previousInput[commonLength] == input[commonLength])
            {
                commonLength++;
            }

            // At the edit boundary a partial key can become a complete code or alias.
            stableLength = Math.Max(0, commonLength - indexData.InputWindow + 1);
            Array.Copy(_phoneticBranches, phonetics, stableLength);
            Array.Copy(_readingStarts, readingStarts, stableLength);
        }

        Dictionary<string, List<ImeProjectionEntry>> PhoneticsAt(int position)
        {
            if (phonetics[position] is { } cached)
            {
                return cached;
            }

            var result = new Dictionary<string, List<ImeProjectionEntry>>(StringComparer.Ordinal);
            phonetics[position] = result;
            var available = input.Length - position;
            var first = char.ToLowerInvariant(input[position]);
            if (indexData.InputPrefixes.TryGetValue(first, out var longerCodes))
            {
                foreach (var item in longerCodes)
                {
                    var projected = item.Projection;
                    var length = Math.Min(available, projected.Input.Length);
                    if (Matches(position, projected.Input[..length], false) ||
                        (!fullPinyin && Matches(position, projected.Input[..1], false)))
                    {
                        Add(item);
                    }
                }
            }

            var oneKey = first.ToString();
            if (Matches(position, oneKey, false) && indexData.InputCodes.TryGetValue(oneKey, out var oneKeyCodes))
            {
                foreach (var item in oneKeyCodes)
                {
                    Add(item);
                }
            }

            return result;

            void Add((string Syllable, ImeProjectionEntry Projection) item)
            {
                if (!result.TryGetValue(item.Syllable, out var alternatives))
                {
                    result.Add(item.Syllable, alternatives = []);
                }

                alternatives.Add(item.Projection);
            }
        }

        bool CanNarrowReadings(int start)
        {
            if (input.AsSpan(start).Contains('\'') ||
                useShape && (options.LengthPolicy == ImeShapeLengthPolicy.RequiredTwo ||
                    options.CasePolicy != ImeShapeCasePolicy.UppercaseOnly))
            {
                return false;
            }

            if (fullPinyin)
            {
                return true;
            }

            // If a pair is not complete, shorthand can change the boundary. Retain
            // the complete entry matcher for that input instead of guessing a split.
            if (!shorthand || !layoutProjection.IsFixedTwoKey)
            {
                return false;
            }

            for (var position = start; position < input.Length;)
            {
                if (options.CasePolicy != ImeShapeCasePolicy.LowercaseOnly && char.IsUpper(input[position]))
                {
                    position++;
                    continue;
                }

                if (position + 1 == input.Length)
                {
                    break;
                }

                if (!completeSyllables[position])
                {
                    return false;
                }

                position += 2;
            }

            return true;
        }

        int[] NarrowReadings(int start)
        {
            var matches = new HashSet<int>();
            var visited = new HashSet<(int Position, string Reading)>();
            Visit(start, string.Empty);
            AddAliases(start, matches);
            return matches.Order().ToArray();

            void Visit(int position, string head)
            {
                if (!visited.Add((position, head)))
                {
                    return;
                }

                var key = (position, head);
                if (!readingTransitions.TryGetValue(key, out var transitions))
                {
                    if (position < stableLength && _readingTransitions.TryGetValue(key, out transitions))
                    {
                        readingTransitionReuses++;
                    }
                    else
                    {
                        transitions = BuildTransitions(position, head).ToArray();
                        readingTransitionBuilds++;
                    }

                    readingTransitions.Add(key, transitions);
                }

                foreach (var transition in transitions)
                {
                    matches.UnionWith(indexData.Readings.Find(transition.Reading, false));
                    var next = position + transition.Length;
                    if (transition.Incomplete || next >= input.Length || !indexData.Readings.HasContinuation(transition.Reading))
                    {
                        continue;
                    }

                    Visit(next, transition.Reading);
                    if (useShape && options.Placement is ImeShapePlacement.PerCharacter or ImeShapePlacement.Both)
                    {
                        // This is an over-approximation: only the entry matcher can verify the text's shape alias.
                        for (var length = 1; length <= 2 && next + length < input.Length && char.IsUpper(input[next + length - 1]); length++)
                        {
                            var permitsLength = length == 1 ? options.LengthPolicy != ImeShapeLengthPolicy.OptionalTwo
                                : options.LengthPolicy != ImeShapeLengthPolicy.OptionalOne;
                            if (permitsLength)
                            {
                                Visit(next + length, transition.Reading);
                            }
                        }
                    }
                }
            }
        }

        IEnumerable<ReadingTransition> BuildTransitions(int position, string head)
        {
            var remaining = input.Length - position;
            foreach (var (syllable, alternatives) in PhoneticsAt(position))
            {
                var reading = head.Length == 0 ? syllable : head + ' ' + syllable;
                foreach (var length in alternatives.Select(item => item.Input.Length).Distinct())
                {
                    if (length > remaining)
                    {
                        yield return new(reading, remaining, true);
                        continue;
                    }

                    if (alternatives.Any(item => item.Input.Length == length && Matches(position, item.Input, false)))
                    {
                        yield return new(reading, length, false);
                    }
                }
            }
        }

        void AddAliases(int start, HashSet<int> matches)
        {
            foreach (var (alias, entries) in indexData.AliasStarts)
            {
                if (Matches(start, alias, false))
                {
                    matches.UnionWith(entries);
                }
            }
        }

        List<DecodedPath> Edges(int start)
        {
            if (edges.TryGetValue(start, out var cached))
            {
                return cached;
            }

            var result = new List<DecodedPath>();
            edges.Add(start, result);
            var indices = CanNarrowReadings(start) ? NarrowReadings(start) : GetStartingEntries(start);
            foreach (var entryIndex in indices)
            {
                MatchEntry(entryIndex);
            }

            int[] GetStartingEntries(int start)
            {
                if (readingStarts[start] is { } cachedStarts)
                {
                    return cachedStarts;
                }

                var available = input.Length - start;
                var allowed = PhoneticsAt(start).Where(pair => pair.Value.Any(projected =>
                    Matches(start, projected.Input[..Math.Min(available, projected.Input.Length)], false) ||
                    shorthand && !completeSyllables[start] && projected.Initial.Length > 0 &&
                    layoutProjection.IsInitialKey(projected.Input[0])))
                    .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
                var matched = indexData.Readings.FindStarts(allowed).ToHashSet();
                AddAliases(start, matched);
                return readingStarts[start] = matched.Order().ToArray();
            }

            void MatchEntry(int entryIndex)
            {
                var topologyEntry = lexicon.Entries[entryIndex];
                var entry = lexicon.UserFrequencies.TryGetValue
                    ((topologyEntry.Text, topologyEntry.CanonicalReading), out var count)
                    ? topologyEntry with { UserFrequency = count, SourceKind = DictionaryCandidateSourceKind.User }
                    : topologyEntry;
                entryVisits++;
                var syllables = indexData.Syllables[topologyEntry];
                MatchSyllable(0, start, [], 0);
                foreach (var alias in indexData.Aliases[topologyEntry])
                {
                    if (Matches(start, alias.Input, false))
                    {
                        Finish
                        (
                            start + alias.Input.Length,
                            [
                                new
                                (
                                    ImeEvidenceKind.LookupAlias, new(start, alias.Input.Length), 0,
                                    input.Substring(start, alias.Input.Length), entry.CanonicalReading, null
                                )
                            ], 0
                        );
                    }
                }

                void Pending(IReadOnlyList<ImePathEvidence> evidence, int missing)
                {
                    result.Add
                    (
                        new
                        (
                            entry.Text, entry.CanonicalReading, EntryFrequency(entry), (int)entry.SourceKind,
                            new(ImeInterpretationKind.IncompleteShape, input.Length, null, "", [], evidence), missing, 0
                        )
                    );
                }

                void Finish(int end, IReadOnlyList<ImePathEvidence> evidence, int missing)
                {
                    if (separated && end < input.Length && input[end] == '\'')
                    {
                        end++;
                    }

                    var segment = new ImeConfirmedSegment
                        (entry.Text, entry.CanonicalReading, start, end - start, 0, entry.Text.Length);
                    result.Add
                    (
                        new
                        (
                            entry.Text, entry.CanonicalReading, EntryFrequency(entry), (int)entry.SourceKind,
                            new
                            (
                                end == input.Length ? ImeInterpretationKind.Complete : ImeInterpretationKind.Partial,
                                end, new(start, end - start), input[end..], [segment], evidence
                            ), missing,
                            Math.Log(1d + Math.Max(0, EntryFrequency(entry))) - indexData.LogFrequencyMass
                        )
                    );
                }

                void MatchSyllable
                    (int syllableIndex, int position, IReadOnlyList<ImePathEvidence> evidence, int missing)
                {
                    syllableVisits++;
                    if (syllableIndex > 0 && (fullPinyin || shorthand && syllableIndex < syllables.Length) &&
                        position < input.Length && input[position] == '\'')
                    {
                        position++;
                    }

                    if (syllableIndex == syllables.Length)
                    {
                        Finish(position, evidence, missing);
                        if (useShape && options?.Placement is ImeShapePlacement.AfterWord or ImeShapePlacement.Both)
                        {
                            foreach (var alias in WordShapes(entry.Text))
                            {
                                MatchShape
                                (
                                    alias, position, syllableIndex - 1, ImeEvidenceKind.AfterWordShape,
                                    evidence, missing, (end, ev) => Finish(end, ev, missing)
                                );
                            }
                        }

                        return;
                    }

                    if (position == input.Length)
                    {
                        return;
                    }

                    var syllable = syllables[syllableIndex];
                    if (!PhoneticsAt(position).TryGetValue(syllable, out var alternatives))
                    {
                        return;
                    }

                    foreach (var projection in alternatives)
                    {
                        if (Matches(position, projection.Input, false))
                        {
                            Advance(projection.Input.Length, 0);
                        }

                        var canUseInitial = shorthand && projection.Initial.Length > 0 &&
                                            layoutProjection.IsInitialKey(projection.Input[0]);
                        if (fullPinyin || syllableIndex == syllables.Length - 1 || canUseInitial)
                        {
                            var limit = Math.Min(projection.Input.Length - 1, input.Length - position);
                            for (var length = 1; length <= limit; length++)
                            {
                                if (!Matches(position, projection.Input[..length], false))
                                {
                                    continue;
                                }

                                var next = position + length;
                                if (!fullPinyin && next < input.Length)
                                {
                                    if (shorthand && completeSyllables[position])
                                    {
                                        continue;
                                    }

                                    var nextKey = char.ToLowerInvariant(input[next]);
                                    var explicitBoundary = canUseInitial && nextKey == '\'';
                                    // A lone final prefix must not turn a mismatched tail into a word candidate.
                                    var implicitBoundary = canUseInitial && layoutProjection.IsInitialKey(nextKey) &&
                                        Matches(next, nextKey.ToString(), false) &&
                                        (syllableIndex == 0 || syllableIndex < syllables.Length - 1 ||
                                         evidence.Any(e => e.Kind == ImeEvidenceKind.Phonetic && e.Range.Length == 1));
                                    if (!explicitBoundary && !implicitBoundary &&
                                        lexicon.Projection.Entries.Any
                                            (p => p.Input.Length > length && Matches(position, p.Input, false)))
                                    {
                                        continue;
                                    }
                                }

                                if (fullPinyin)
                                {
                                    if (syllableIndex == syllables.Length - 1 && position + length == input.Length)
                                    {
                                        var phonetic = evidence.Append
                                        (
                                            new ImePathEvidence
                                            (
                                                ImeEvidenceKind.Phonetic,
                                                new(position, length), syllableIndex, input.Substring(position, length),
                                                syllable, null
                                            )
                                        ).ToArray();
                                        if (projection.Initial + projection.Final != syllable)
                                        {
                                            phonetic = phonetic.Append
                                            (
                                                new ImePathEvidence
                                                (
                                                    ImeEvidenceKind.Fuzzy,
                                                    new(position, length), syllableIndex,
                                                    projection.Initial + projection.Final, syllable, null
                                                )
                                            ).ToArray();
                                        }

                                        Finish(input.Length, phonetic, missing + projection.Input.Length - length);
                                    }
                                }
                                else
                                {
                                    Advance(length, projection.Input.Length - length);
                                }
                            }
                        }

                        void Advance(int length, int absent)
                        {
                            var phonetic = evidence.Append
                            (
                                new ImePathEvidence
                                (
                                    ImeEvidenceKind.Phonetic,
                                    new(position, length), syllableIndex, input.Substring(position, length), syllable,
                                    null
                                )
                            ).ToArray();
                            if (projection.Initial + projection.Final != syllable)
                            {
                                phonetic = phonetic.Append
                                (
                                    new ImePathEvidence
                                    (
                                        ImeEvidenceKind.Fuzzy,
                                        new(position, length), syllableIndex, projection.Initial + projection.Final,
                                        syllable, null
                                    )
                                ).ToArray();
                            }

                            var next = position + length;
                            if (options?.LengthPolicy != ImeShapeLengthPolicy.RequiredTwo)
                            {
                                MatchSyllable(syllableIndex + 1, next, phonetic, missing + absent);
                            }

                            if (useShape && options?.Placement is ImeShapePlacement.PerCharacter or ImeShapePlacement.Both &&
                                syllableIndex < entry.Text.Length)
                            {
                                foreach (var alias in indexData.CharacterShapes(entry.Text[syllableIndex].ToString()))
                                {
                                    MatchShape
                                    (
                                        alias, next, syllableIndex, ImeEvidenceKind.PerCharacterShape, phonetic,
                                        missing + absent,
                                        (end, ev) => MatchSyllable(syllableIndex + 1, end, ev, missing + absent)
                                    );
                                }
                            }
                        }
                    }
                }

                void MatchShape
                (
                    string alias, int position, int syllableIndex, ImeEvidenceKind kind,
                    IReadOnlyList<ImePathEvidence> evidence, int missing,
                    Action<int, IReadOnlyList<ImePathEvidence>> next
                )
                {
                    int[] lengths = options?.LengthPolicy switch
                    {
                        ImeShapeLengthPolicy.OptionalOne => [1],
                        ImeShapeLengthPolicy.OptionalTwo or ImeShapeLengthPolicy.RequiredTwo => [2],
                        _ => [1, 2],
                    };
                    foreach (var length in lengths)
                    {
                        if (alias.Length < length)
                        {
                            continue;
                        }

                        var available = Math.Min(length, input.Length - position);
                        if (!Matches(position, alias[..available], true))
                        {
                            continue;
                        }

                        var ev = available == 0
                            ? evidence
                            : evidence.Append
                            (
                                new ImePathEvidence
                                (
                                    kind,
                                    new(position, available), syllableIndex, input.Substring(position, available),
                                    entry.CanonicalReading, alias
                                )
                            ).ToArray();
                        if (available == length)
                        {
                            next(position + length, ev);
                        }
                        else if (syllableIndex == syllables.Length - 1 &&
                                 (available > 0 || options?.LengthPolicy == ImeShapeLengthPolicy.RequiredTwo))
                        {
                            Pending(ev, missing);
                        }
                    }
                }
            }

            return result;
        }

        var paths = input.Length == 0 ? [] : Edges(0).ToList();
        var hasWholeEntry = paths.Any(path => path.Path.Kind == ImeInterpretationKind.Complete &&
            path.Path.ConsumedRange.HasValue && path.Path.Segments.Count == 1 && path.Missing == 0);
        if (!hasWholeEntry && FindBestSentence() is { } sentence)
        {
            paths.Add(sentence);
        }

        DecodedPath? FindBestSentence()
        {
            var states = new Dictionary<(int Source, bool Shape), DecodedPath>[input.Length + 1];
            DecodedPath? bestSentence = null;
            for (var start = 0; start < input.Length; start++)
            {
                if (start > 0 && states[start] is null)
                {
                    continue;
                }

                IEnumerable<DecodedPath?> prefixes = start == 0 ? [null] : states[start].Values;
                foreach (var prefix in prefixes)
                foreach (var edge in Edges(start))
                {
                    if (edge.Path.ConsumedRange is null)
                    {
                        continue;
                    }

                    var path = prefix is null ? edge : Combine(prefix, edge);
                    var end = path.Path.CoverageEnd;
                    if (end == input.Length && path.Path.Segments.Count > 1 &&
                        (bestSentence is null || Compare(path, bestSentence) < 0))
                    {
                        bestSentence = path;
                    }

                    var state = states[end] ??= [];
                    var key = (path.Source, HasShape(path.Path));
                    if (!state.TryGetValue(key, out var previous) || Compare(path, previous) < 0)
                    {
                        state[key] = path;
                    }
                }
            }

            return bestSentence;
        }

        var orderedGroups = paths.GroupBy
            (p => (p.Text, p.Reading, p.Path.Kind, p.Path.CoverageEnd,
                p.Path.RemainingInput, Segments: string.Join('|', p.Path.Segments))
            )
            .Select(g => g.Order(Comparer<DecodedPath>.Create(Compare)).ToArray())
            .OrderBy(g => g[0], Comparer<DecodedPath>.Create(Compare)).ToArray();
        var results = new List<ImeConversionCandidate>();
        for (var ordinal = 0; ordinal < orderedGroups.Length; ordinal++)
        {
            var group = orderedGroups[ordinal];
            var primary = group[0];
            var selectable = primary.Path.ConsumedRange.HasValue;
            results.Add
            (
                new
                (
                    new(primary.Text, primary.Reading, primary.Frequency),
                    selectable && input == _reading ? new(_contextId, _revision, ordinal) : null,
                    group.Select(p => p.Path).DistinctBy(p => string.Join('|', p.Evidence)).ToArray(),
                    new
                    (
                        selectable ? 0 : 1, primary.Path.CoverageEnd, primary.Source, Strategy(primary.Path),
                        primary.Frequency
                    )
                )
            );
        }

        _lastDecodeMetrics =
            $"positions={edges.Count}; entryVisits={entryVisits}; syllableVisits={syllableVisits}; paths={paths.Count}; candidates={results.Count}; readingTransitionBuilds={readingTransitionBuilds}; readingTransitionReuses={readingTransitionReuses};";
        _phoneticBranches = phonetics;
        _readingStarts = readingStarts;
        _readingTransitions = readingTransitions;
        _decodedInput = input;
        _decodedLexicon = lexicon;
        _decodedOptions = _options;
        _decodedRules = rules;
        _decodedRevision = _revision;
        return _decodedCandidates = results;

        int Compare(DecodedPath left, DecodedPath right)
        {
            var compare = (left.Path.ConsumedRange is null).CompareTo(right.Path.ConsumedRange is null);
            if (compare != 0)
            {
                return compare;
            }

            compare = right.Path.CoverageEnd.CompareTo(left.Path.CoverageEnd);
            if (compare != 0)
            {
                return compare;
            }

            compare = left.Missing.CompareTo(right.Missing);
            if (compare != 0)
            {
                return compare;
            }

            compare = left.Source.CompareTo(right.Source);
            if (compare != 0)
            {
                return compare;
            }

            compare = Strategy(left.Path).CompareTo(Strategy(right.Path));
            if (compare != 0)
            {
                return compare;
            }

            compare = right.Weight.CompareTo(left.Weight);
            if (compare != 0)
            {
                return compare;
            }

            compare = left.Path.Segments.Count.CompareTo(right.Path.Segments.Count);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.CompareOrdinal(left.Reading, right.Reading);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.CompareOrdinal(left.Text, right.Text);
            if (compare != 0)
            {
                return compare;
            }

            compare = string.CompareOrdinal
                (string.Join('|', left.Path.Segments), string.Join('|', right.Path.Segments));
            return compare != 0
                ? compare
                : string.CompareOrdinal(string.Join('|', left.Path.Evidence), string.Join('|', right.Path.Evidence));
        }

        int Strategy(ImeInterpretation path) => options?.SortPolicy switch
        {
            ImeCandidateSortPolicy.PhoneticFirst => HasShape(path) ? 1 : 0,
            ImeCandidateSortPolicy.ShapeFirst => HasShape(path) ? 0 : 1,
            _ => 0,
        };

        IEnumerable<string> WordShapes(string text) => text.Length == 1
            ? indexData.CharacterShapes(text)
            : indexData.CharacterShapes(text[..1]).SelectMany
            (first =>
                indexData.CharacterShapes(text[^1..]).Select(last => first[..1] + last[..1])
            ).Distinct();

        bool Matches(int position, string code, bool shape)
        {
            if (position + code.Length > input.Length)
            {
                return false;
            }

            for (var i = 0; i < code.Length; i++)
            {
                var c = input[position + i];
                var upper = char.IsUpper(c);
                if (options is not null && (shape
                        ? options.CasePolicy == ImeShapeCasePolicy.UppercaseOnly && !upper ||
                          options.CasePolicy == ImeShapeCasePolicy.LowercaseOnly && upper
                        : options.CasePolicy != ImeShapeCasePolicy.LowercaseOnly && upper))
                {
                    return false;
                }

                if (char.ToLowerInvariant(c) != code[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static bool HasShape(ImeInterpretation path) => path.Evidence.Any
    (e =>
        e.Kind is ImeEvidenceKind.PerCharacterShape or ImeEvidenceKind.AfterWordShape
    );

    private static DecodedPath Combine(DecodedPath head, DecodedPath tail)
    {
        var confirmed = head.Path.Segments.Concat
        (
            tail.Path.Segments.Select
            (s => s with
                {
                    OutputStart = s.OutputStart + head.Text.Length
                }
            )
        ).ToArray();
        return new
        (
            head.Text + tail.Text, Join(head.Reading, tail.Reading), Math.Min(head.Frequency, tail.Frequency),
            Math.Max(head.Source, tail.Source), tail.Path with
            {
                ConsumedRange = tail.Path.ConsumedRange is null ? null : new(0, tail.Path.CoverageEnd),
                Segments = confirmed,
                Evidence = head.Path.Evidence.Concat(tail.Path.Evidence).ToArray()
            }, head.Missing + tail.Missing, head.Weight + tail.Weight
        );
    }

    private static int EntryFrequency
        (ImePhoneticEntry entry) => (int)Math.Min(int.MaxValue, (long)entry.BaseFrequency + entry.UserFrequency);

    private static string Join(string first, string second) => first.Length == 0 ? second : first + " " + second;
}