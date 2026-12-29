using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore.Tests;

public class SpecialInputTests
{
    private class TestFunction(params string[] codes) : ImeSpecialInputFunction(codes)
    {
        public override IReadOnlyList<ImeCandidate> QueryCandidates(int maxCount) =>
            [new("first", ""), new("second", "")];

        public override ImeProcessResult Confirm(ImeContext context, ImeCandidate selected) =>
            new(context.Snapshot, "confirmed:" + selected.Text, true);
    }

    private sealed class DynamicFunction() : TestFunction("/a", "/abc")
    {
        public string Value { get; set; } = "displayed";

        public override IReadOnlyList<ImeCandidate> QueryCandidates(int maxCount) => [new(Value, "")];
    }

    private sealed class StartCompositionFunction() : TestFunction("/a")
    {
        public override ImeProcessResult Confirm(ImeContext context, ImeCandidate selected) =>
            context.SetComposition("ni");
    }

    private static TestFunction Function() => new("/a", "/ABC", "/x1");

    private static IImeDictionary Dictionary() => new InMemoryImeDictionary
        (new ImeLexicon([new("你", "ni", 1)], [], ImeProjectionDefinition.FullPinyin, 1));

    private static ImeContext Create(ImeSpecialInputFunction function) => new
    (
        Dictionary(), new ImeInputOptions
        {
            CasePolicy = ImeShapeCasePolicy.UppercaseOnly,
            Placement = ImeShapePlacement.Both,
            LengthPolicy = ImeShapeLengthPolicy.OptionalOneOrTwo,
            AutoCommit = ImeAutoCommitPolicy.Unique,
            SpecialInput = new([function])
        }, null
    );

    [Theory]
    [InlineData("/A")]
    [InlineData("/abc")]
    [InlineData("/x1")]
    public void WhenTypingAliasThenSpaceConfirmsSelectedCandidate(string code)
    {
        var context = Create(Function());
        foreach (var character in code)
        {
            context.ProcessKey(ImeKey.FromCharacter(character));
        }

        context.ProcessKey(new(ImeKeyKind.NextCandidate));
        var result = context.ProcessKey(new(ImeKeyKind.Space));
        Assert.Equal(("confirmed:second", false), (result.CommitText, result.Snapshot.IsComposing));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("invalid")]
    [InlineData("/a-")]
    [InlineData("/a/")]
    [InlineData("/á")]
    public void WhenCodeInvalidThenCatalogRejectsIt(string code)
    {
        Assert.Throws<ArgumentException>(() => new ImeSpecialInputCatalog([new TestFunction(code)]));
    }

    [Fact]
    public void WhenCodesDifferOnlyByCaseThenCatalogRejectsDuplicate()
    {
        var duplicate = new TestFunction("/AbC");
        Assert.Throws<ArgumentException>(() => new ImeSpecialInputCatalog([Function(), duplicate]));
    }

    [Fact]
    public void WhenQueryingAgainThenDisplayedDynamicCandidateIsStillConfirmed()
    {
        var function = new DynamicFunction();
        var context = Create(function);
        context.SetComposition("/a");
        function.Value = "new";
        context.QueryConversionList("/abc");
        var result = context.SelectDisplayedCandidate(context.CandidateRevision, 0);
        Assert.Equal("confirmed:displayed", result.CommitText);
    }

    [Fact]
    public void WhenQueryHasLimitThenOnlyRequestedCandidatesAreReturned()
    {
        Assert.Equal("first", Assert.Single(Create(Function()).QueryConversionList("/A", 1)).Text);
    }

    [Theory]
    [InlineData("/ab")]
    [InlineData("/abc1")]
    public void WhenCodeIsNotExactThenNoFunctionMatches(string code)
    {
        Assert.Empty(Create(Function()).QueryConversionList(code));
    }

    [Fact]
    public void WhenConfirmStartsCompositionThenNewCompositionSurvives()
    {
        var context = Create(new StartCompositionFunction());
        context.SetComposition("/a");
        var result = context.ProcessKey(new(ImeKeyKind.Space));
        Assert.Equal(((string?)null, "ni"), (result.CommitText, result.Snapshot.Composition.Reading));
    }

    [Fact]
    public void WhenReadingDetailedSnapshotThenOnlyDisplayCandidatesArePresent()
    {
        var context = Create(Function());
        context.SetComposition("/a");
        var snapshot = context.DetailedSnapshot;
        Assert.Equal((2, 0), (snapshot.Session.Candidates.Count, snapshot.Page.TotalCount));
    }

    [Fact]
    public void WhenEditingQueryingOrCancellingThenConfirmationNeverRuns()
    {
        var function = new CountingFunction();
        var context = Create(function);
        context.SetComposition("/a");
        context.QueryConversionList("/abc");
        context.ProcessKey(new(ImeKeyKind.Backspace));
        context.ProcessKey(ImeKey.FromCharacter('a'));
        context.ProcessKey(new(ImeKeyKind.Escape));
        Assert.Equal(0, function.ConfirmationCount);
    }

    private sealed class CountingFunction() : TestFunction("/a", "/abc")
    {
        public int ConfirmationCount { get; private set; }

        public override ImeProcessResult Confirm(ImeContext context, ImeCandidate selected)
        {
            ConfirmationCount++;
            return base.Confirm(context, selected);
        }
    }

    [Fact]
    public void WhenPunctuationFollowsFunctionThenOriginalCodeIsPreserved()
    {
        var context = Create(Function());
        context.SetComposition("/a");
        var result = context.ProcessKey(ImeKey.FromCharacter(','));
        Assert.Equal("/a，", result.CommitText);
    }

    [Fact]
    public void WhenEnterFollowsFunctionThenOriginalCodeIsCommitted()
    {
        var context = Create(Function());
        context.SetComposition("/a");
        Assert.Equal("/a", context.ProcessKey(new(ImeKeyKind.Enter)).CommitText);
    }

    [Fact]
    public void WhenRevisionChangesThenOldPointerSelectionIsRejected()
    {
        var context = Create(Function());
        context.SetComposition("/a");
        var old = context.CandidateRevision;
        context.SetComposition("/abc");
        Assert.False(context.SelectDisplayedCandidate(old, 0).Handled);
    }

    [Fact]
    public void WhenDictionaryAndRulesChangeThenBindingsSurvive()
    {
        var context = Create(Function());
        context.SetComposition("/a");
        var updated = context.PrepareDictionaryChange(Dictionary()).PrepareFuzzyRulesChange([ImeFuzzyRule.ShS]);
        Assert.Equal("confirmed:first", updated.ProcessKey(new(ImeKeyKind.Space)).CommitText);
    }

    [Fact]
    public void WhenSessionsShareBindingsThenCandidateSelectionsRemainIndependent()
    {
        var first = Create(Function());
        var second = first.PrepareDictionaryChange(Dictionary());
        first.SetComposition("/a");
        second.SetComposition("/abc");
        second.ProcessKey(new(ImeKeyKind.NextCandidate));
        Assert.Equal("confirmed:first", first.ProcessKey(new(ImeKeyKind.Space)).CommitText);
    }
}
