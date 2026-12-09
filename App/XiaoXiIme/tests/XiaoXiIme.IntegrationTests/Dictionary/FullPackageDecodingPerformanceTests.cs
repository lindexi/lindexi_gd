using XiaoXiIme.Dictionary;
using XiaoXiIme.ImeCore;

namespace XiaoXiIme.IntegrationTests;

[Collection(nameof(ProductionDictionaryCollection))]
public class SharedPackageDecodingTests(ProductionDictionaryFixture fixture)
{
    [Fact]
    public void EveryProjectionUsesTheSameCanonicalEntryList()
    {
        var path = DictionaryPackageLocations.GetDistributionPackageDirectory(fixture.HostRoot);
        var shared = DictionaryPackageLoader.Load(path).GetLexicon().Entries;

        Assert.All(PhoneticSchemeCatalog.All.Where(item => item.ProductScheme.HasValue), item =>
            Assert.Same(shared, DictionaryPackageLoader.Load(path, item.SchemeId).GetLexicon().Entries));
    }

    [Theory]
    [InlineData("fullPinyin", "nihao", 0)]
    [InlineData("xiaoheDoublePinyin", "niRXhcNZ", 2)]
    public void ProductionPackageMatchesOnlySupportedShapeEvidence(string scheme, string input, int shapeCount)
    {
        var path = DictionaryPackageLocations.GetDistributionPackageDirectory(fixture.HostRoot);
        var context = new ImeContext(DictionaryPackageLoader.Load(path, scheme));

        Assert.Contains(context.QueryInterpretations(input).Candidates, candidate => candidate.Candidate.Text == "你好" &&
            candidate.Interpretations.Any(path => path.Kind == ImeInterpretationKind.Complete &&
                path.Evidence.Count(evidence => evidence.Kind == ImeEvidenceKind.PerCharacterShape) == shapeCount));
    }
}
