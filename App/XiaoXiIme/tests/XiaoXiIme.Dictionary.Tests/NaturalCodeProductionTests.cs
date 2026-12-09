using XiaoXiIme.Foundation;

namespace XiaoXiIme.Dictionary.Tests;

public class NaturalCodeProductionTests
{
    [Theory]
    [InlineData("a", "a")]
    [InlineData("b", "ou")]
    [InlineData("c", "iao")]
    [InlineData("d", "iang uang")]
    [InlineData("e", "e")]
    [InlineData("f", "en")]
    [InlineData("g", "eng")]
    [InlineData("h", "ang")]
    [InlineData("i", "i")]
    [InlineData("j", "an")]
    [InlineData("k", "ao")]
    [InlineData("l", "ai")]
    [InlineData("m", "ian")]
    [InlineData("n", "in")]
    [InlineData("o", "o uo")]
    [InlineData("p", "un")]
    [InlineData("q", "iu")]
    [InlineData("r", "er uan")]
    [InlineData("s", "iong ong")]
    [InlineData("t", "ue ve")]
    [InlineData("u", "u")]
    [InlineData("v", "ui v")]
    [InlineData("w", "ia ua")]
    [InlineData("x", "ie")]
    [InlineData("y", "ing uai")]
    [InlineData("z", "ei")]
    public void EachKeyHasTheIndependentBaselineFinals(string key, string finals)
    {
        var layout = PhoneticSchemeCatalog.All.Single(s => s.SchemeId == "naturalCodeDoublePinyin").Layout!;
        Assert.Equal
        (
            finals.Split(' '),
            layout.Finals.Where(p => p.Value == key[0]).Select(p => p.Key).Order(StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData("lü", "lv")]
    [InlineData("lu:", "lv")]
    [InlineData("lve", "lt")]
    [InlineData("jv", "ju")]
    [InlineData("qve", "qt")]
    [InlineData("xve", "xt")]
    [InlineData("yve", "yt")]
    [InlineData("wo", "wo")]
    [InlineData("zhong", "vs")]
    [InlineData("chi", "ii")]
    [InlineData("shi", "ui")]
    public void SpecialSpellingProjectsToExpectedNaturalCode(string reading, string code)
    {
        Assert.Contains(ImeProjectionDefinition.ForScheme("naturalCodeDoublePinyin").Entries, entry =>
            entry.Initial + entry.Final == PhoneticDictionarySourceParser.CanonicalizeReading(reading) && entry.Input == code);
    }

    [Fact]
    public void CollidingSyllablesAreBothRepresentedInProjection()
    {
        var projection = ImeProjectionDefinition.ForScheme("naturalCodeDoublePinyin");

        Assert.Equal(new[] { "lo", "luo" }, projection.Entries.Where(item => item.Input == "lo")
            .Select(item => item.Initial + item.Final).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("dd", false)]
    [InlineData("dj", true)]
    [InlineData("jd", true)]
    [InlineData("vd", true)]
    [InlineData("er", true)]
    [InlineData("aa", true)]
    [InlineData("lt", true)]
    [InlineData("lo", true)]
    public void NaturalCodeSyllableLegalityIsIndependentOfLexicon(string code, bool expected)
    {
        Assert.Equal(expected, ImeProjectionDefinition.ForScheme("naturalCodeDoublePinyin").IsCompleteSyllableCode(code));
    }

    [Theory]
    [InlineData('d', true)]
    [InlineData('v', true)]
    [InlineData('e', false)]
    [InlineData('\'', false)]
    public void NaturalCodeInitialKeysComeFromLayout(char key, bool expected)
    {
        Assert.Equal(expected, ImeProjectionDefinition.ForScheme("naturalCodeDoublePinyin").IsInitialKey(key));
    }

    [Fact]
    public void NaturalCodeHasStablePersistedIdentity()
    {
        Assert.Equal
        (
            (ImeProductInputScheme)6,
            PhoneticSchemeCatalog.All.Single(s => s.SchemeId == "naturalCodeDoublePinyin").ProductScheme
        );
    }
}