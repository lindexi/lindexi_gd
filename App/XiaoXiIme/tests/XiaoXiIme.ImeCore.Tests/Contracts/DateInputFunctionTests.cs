using System.Globalization;
using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore.Tests;

public class DateInputFunctionTests
{
    private static ImeContext CreateContext() => new(new InMemoryImeDictionary(
        new ImeLexicon([new("你", "ni", 1)], [], ImeProjectionDefinition.FullPinyin, 1)));

    [Fact]
    public void WhenTypingDateThenAllFormatsUseTheSameLocalTime()
    {
        var context = CreateContext();
        var before = DateTime.Now.AddSeconds(-1);
        foreach (var character in "/date")
        {
            context.ProcessKey(ImeKey.FromCharacter(character));
        }

        var candidates = context.Snapshot.Candidates;
        var local = DateTime.ParseExact(candidates[2].Text, "yyyy年M月d日 HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.InRange(local, before, DateTime.Now);
        var texts = new List<string>();
        foreach (var candidate in candidates)
        {
            texts.Add(candidate.Text);
        }

        Assert.Equal(new[]
        {
            local.ToString("yyyy年M月d日", CultureInfo.InvariantCulture),
            local.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            local.ToString("yyyy年M月d日 HH:mm:ss", CultureInfo.InvariantCulture),
            local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            local.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture),
            local.ToString("yyyy.MM.dd", CultureInfo.InvariantCulture),
            local.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
        }, texts);
    }

    [Fact]
    public void WhenSelectingTimeThenSpaceCommitsDisplayedTime()
    {
        var context = CreateContext();
        var displayed = context.SetComposition("/DATE").Snapshot.Candidates[1].Text;
        context.ProcessKey(new(ImeKeyKind.NextCandidate));
        var result = context.ProcessKey(new(ImeKeyKind.Space));
        Assert.Equal((displayed, false), (result.CommitText, result.Snapshot.IsComposing));
    }

    [Fact]
    public void WhenDateQueryIsLimitedThenOnlyRequestedFormatsAreReturned()
    {
        Assert.Equal(2, CreateContext().QueryConversionList("/date", 2).Count);
    }
}
