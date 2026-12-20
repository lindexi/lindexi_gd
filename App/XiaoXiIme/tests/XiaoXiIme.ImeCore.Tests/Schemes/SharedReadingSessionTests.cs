using XiaoXiIme.Dictionary;

namespace XiaoXiIme.ImeCore.Tests;

public class SharedReadingSessionTests
{
    [Theory]
    [InlineData("fullPinyin", "niha", "nihao", "nihai")]
    [InlineData("xiaoheDoublePinyin", "nih", "nihc", "nihd")]
    public void AppendAndEditProduceSamePathsAsFreshQuery(string scheme, string prefix, string complete, string edited)
    {
        var dictionary = new InMemoryImeDictionary(new ImeLexicon(
            [new("first", "ni hao", 100), new("second", "ni hai", 80), new("third", "ni", 50)],
            [], ImeProjectionDefinition.ForScheme(scheme), 1));
        var session = new ImeContext(dictionary);
        var inputs = new[] { prefix, complete, edited, prefix };

        Assert.Equal(inputs.Select(input => Signature(new ImeContext(dictionary), input)),
            inputs.Select(input => Signature(session, input)));
    }

    [Fact]
    public void AppendRetainsMatchingShapeCandidateBelowFirstPage()
    {
        var entries = Enumerable.Range(0, 120).Select(index => new ImePhoneticEntry($"common{index}", "ni", 100))
            .Append(new ImePhoneticEntry("你", "ni", 1)).ToArray();
        var dictionary = new InMemoryImeDictionary(new ImeLexicon(entries, [new("你", "rx", "fixture")],
            ImeProjectionDefinition.XiaoheDoublePinyin, 1));
        var session = new ImeContext(dictionary);
        var initial = session.QueryInterpretations("ni", limit: 9);

        Assert.DoesNotContain(initial.Candidates, candidate => candidate.Candidate.Text == "你");
        Assert.Contains(session.QueryInterpretations("niR", limit: 9).Candidates, candidate => candidate.Candidate.Text == "你" &&
            candidate.Interpretations.Any(path => path.Kind == ImeInterpretationKind.Complete && path.CoverageEnd == 3));
    }

    [Theory]
    [InlineData("fullPinyin", "niha", "nihao", "nihai")]
    [InlineData("xiaoheDoublePinyin", "nih", "nihc", "nihd")]
    public void MultiSyllableQueryDoesNotVisitIncompatibleSameInitialEntries(string scheme, string prefix, string input, string edit)
    {
        var entries = Enumerable.Range(0, 1000).Select(index => new ImePhoneticEntry($"common{index}", "ni men", 10))
            .Concat([new("first", "ni hao", 10), new("second", "ni hai", 10)]).ToArray();
        var dictionary = new InMemoryImeDictionary(new ImeLexicon(entries, [], ImeProjectionDefinition.ForScheme(scheme), 0));
        var session = new ImeContext(dictionary);
        _ = session.QueryInterpretations(prefix);
        var actual = Signature(session, input);
        var field = typeof(ImeContext).GetField("_lastDecodeMetrics",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var metrics = Assert.IsType<string>(field?.GetValue(session));

        Assert.Contains("entryVisits=1;", metrics);
        Assert.Equal(Signature(new ImeContext(dictionary), input), actual);
        Assert.Equal(Signature(new ImeContext(dictionary), edit), Signature(session, edit));
    }

    [Fact]
    public void AppendingMoqiSuffixReusesBothPhoneticTransitionsWithoutVisitingUnrelatedEntries()
    {
        var entries = Enumerable.Range(0, 1000).Select(index => new ImePhoneticEntry($"common{index}", "ni men", 10))
            .Append(new ImePhoneticEntry("你好", "ni hao", 10)).ToArray();
        var dictionary = new InMemoryImeDictionary(new ImeLexicon(entries,
            [new("你", "rx", "fixture"), new("好", "nz", "fixture")], ImeProjectionDefinition.XiaoheDoublePinyin, 0));
        var session = new ImeContext(dictionary);
        _ = session.QueryInterpretations("nihc");
        var actual = Signature(session, "nihcR");
        var field = typeof(ImeContext).GetField("_lastDecodeMetrics",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var metrics = Assert.IsType<string>(field?.GetValue(session));

        Assert.Contains("entryVisits=1;", metrics);
        Assert.Contains("readingTransitionReuses=2;", metrics);
        Assert.Contains(session.QueryInterpretations("nihcR").Candidates, candidate => candidate.Candidate.Text == "你好" &&
            candidate.Interpretations.Any(path => path.Kind == ImeInterpretationKind.Complete &&
                path.Evidence.Any(item => item.Kind == ImeEvidenceKind.AfterWordShape)));
        Assert.Equal(Signature(new ImeContext(dictionary), "nihcR"), actual);
        Assert.Equal(Signature(new ImeContext(dictionary), "niRhc"), Signature(session, "niRhc"));
        Assert.Contains(session.QueryInterpretations("niRhc").Candidates, candidate => candidate.Candidate.Text == "你好" &&
            candidate.Interpretations.Any(path => path.Kind == ImeInterpretationKind.Complete &&
                path.Evidence.Any(item => item.Kind == ImeEvidenceKind.PerCharacterShape)));
        Assert.Equal(Signature(new ImeContext(dictionary), "nihR"), Signature(session, "nihR"));
        Assert.Equal(Signature(new ImeContext(dictionary), "nihc"), Signature(session, "nihc"));
    }

    private static string Signature(ImeContext context, string input) => System.Text.Json.JsonSerializer.Serialize(
        context.QueryInterpretations(input).Candidates.Select(candidate => new { candidate.Candidate, candidate.Interpretations }));
}
