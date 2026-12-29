using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore.Tests;

public class WordCreationTests
{
    private static UserDictionary CreateDictionary() => new(new InMemoryImeDictionary(new ImeLexicon(
        [new("是", "shi", 100), new("的", "de", 90), new("使得", "shi de", 10000),
         new("西", "xi", 80), new("安", "an", 60)], [], ImeProjectionDefinition.FullPinyin, 1)));

    private static ImeContext Begin(UserDictionary dictionary, string code = "/zzc")
    {
        var context = new ImeContext(dictionary, new ImeInputOptions
        {
            CasePolicy = ImeShapeCasePolicy.UppercaseOnly,
            Placement = ImeShapePlacement.Both,
            LengthPolicy = ImeShapeLengthPolicy.OptionalOneOrTwo,
            AutoCommit = ImeAutoCommitPolicy.Unique,
            FuzzyRules = [ImeFuzzyRule.ShS]
        }, dictionaryLearning => dictionary.Learn(dictionaryLearning));
        context.SetComposition(code);
        context.ProcessKey(new(ImeKeyKind.Space));
        return context;
    }

    private static void Type(ImeContext context, string input)
    {
        foreach (var key in input)
        {
            context.ProcessKey(key == ' ' ? new(ImeKeyKind.Space) : ImeKey.FromCharacter(key));
        }
    }

    [Theory]
    [InlineData("/zzc")]
    [InlineData("/CK")]
    [InlineData("/zc")]
    public void AliasesStartAnActiveEmptyComposition(string code)
    {
        var snapshot = Begin(CreateDictionary(), code).Snapshot;
        Assert.Equal((true, "自造词", ""), (snapshot.IsComposing, snapshot.Composition.ModeLabel, snapshot.Composition.Reading));
    }

    [Fact]
    public void FuzzySelectionsRegisterOneCanonicalWord()
    {
        var dictionary = CreateDictionary();
        var context = Begin(dictionary);
        Type(context, "si1de ");
        var result = context.ProcessKey(new(ImeKeyKind.Enter));
        var entry = Assert.Single(dictionary.GetEntries());
        Assert.Equal(("是的", false, "shi de", 1), (result.CommitText, result.Snapshot.IsComposing,
            context.QueryConversionList("shide")[0].Reading, entry.SelectionCount));
    }

    [Fact]
    public void ExplicitSyllableBoundarySurvivesReload()
    {
        var dictionary = CreateDictionary();
        var context = Begin(dictionary);
        Type(context, "xi an ");
        context.ProcessKey(new(ImeKeyKind.Enter));
        var loaded = new ImeContext(new UserDictionary(CreateDictionary(), dictionary.GetEntries()));
        var first = loaded.QueryConversionList("xi'an")[0];
        Assert.Equal(("西安", "xi an", "xi an"), (first.Text, first.Reading, Assert.Single(dictionary.GetEntries()).Reading));
    }

    [Fact]
    public void BackspaceRestoresTheEntireLastSelection()
    {
        var context = Begin(CreateDictionary());
        Type(context, "shi shide ");
        var result = context.ProcessKey(new(ImeKeyKind.Backspace));
        Assert.Equal(("是", "shide"), (result.Snapshot.Composition.ConfirmedText, result.Snapshot.Composition.Reading));
    }

    [Fact]
    public void PartialSelectionKeepsRemainingInputWithoutCommitting()
    {
        var context = Begin(CreateDictionary());
        Type(context, "shide");
        var index = context.Snapshot.Candidates.ToList().FindIndex(c => c.Text == "是");
        var result = context.SelectDisplayedCandidate(context.CandidateRevision, index);
        Assert.Equal(((string?)null, "是", "de"), (result.CommitText, result.Snapshot.Composition.ConfirmedText,
            result.Snapshot.Composition.Reading));
    }

    [Fact]
    public void EnterDoesNotConsumeUnconfirmedInput()
    {
        var context = Begin(CreateDictionary());
        Type(context, "shi de");
        var result = context.ProcessKey(new(ImeKeyKind.Enter));
        Assert.Equal(((string?)null, "是", "de"), (result.CommitText, result.Snapshot.Composition.ConfirmedText,
            result.Snapshot.Composition.Reading));
    }

    [Fact]
    public void PunctuationAndCancellationLeaveDictionaryUntouched()
    {
        var dictionary = CreateDictionary();
        var context = Begin(dictionary);
        Type(context, "shi ,de ");
        var result = context.ProcessKey(new(ImeKeyKind.Escape));
        Assert.Equal((false, 0), (result.Snapshot.IsComposing, dictionary.GetEntries().Count));
    }

    [Theory]
    [InlineData("")]
    [InlineData("de")]
    public void ExternalReplacementEndsDraft(string replacement)
    {
        var context = Begin(CreateDictionary());
        Type(context, "shi ");
        Assert.Null(context.SetComposition(replacement).Snapshot.Composition.ModeLabel);
    }

    [Fact]
    public void PreparedSessionKeepsIndependentDraft()
    {
        var context = Begin(CreateDictionary());
        Type(context, "si ");
        var prepared = context.PrepareDictionaryChange(CreateDictionary()).PrepareFuzzyRulesChange([]);
        context.ProcessKey(new(ImeKeyKind.Backspace));
        Type(prepared, "de ");
        Assert.Equal("是的", prepared.ProcessKey(new(ImeKeyKind.Enter)).CommitText);
    }
}
