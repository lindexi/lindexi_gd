using XiaoXiIme.Cli;
using XiaoXiIme.Dictionary;

namespace XiaoXiIme.Cli.Tests;

public class DefaultDictionaryPackageBuilderTests
{
    [Fact]
    public void BuildEmitsOnlySharedAndShapeDirectories()
    {
        var root = CreateRoot();
        var output = Path.Combine(root, "release");
        DefaultDictionaryPackageBuilder.Build(CreateSources(root), output);

        Assert.Equal(new[] { "Shape", "Shared" }, Directory.GetDirectories(Path.Combine(output, "Dictionaries"))
            .Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BuildPlacesMoqiInIndependentDirectory()
    {
        var root = CreateRoot();
        var output = Path.Combine(root, "release");
        DefaultDictionaryPackageBuilder.Build(CreateSources(root), output);

        Assert.Equal("rb", Assert.Single(DictionaryPackageLoader.LoadShape(Path.Combine(output, "Dictionaries", "Shape", "Moqi"))).ShapeCode);
    }

    [Fact]
    public void BuildRejectsMissingRequiredSource()
    {
        var root = CreateRoot();

        Assert.Throws<InvalidOperationException>(() => DefaultDictionaryPackageBuilder.Build(root, Path.Combine(root, "release")));
    }

    [Theory]
    [InlineData("phonetic/xiaoxiime-project-terms.phonetic.tsv")]
    [InlineData("symbols/sewzc-default.symbols.tsv")]
    public void ReleaseCompilerRejectsMissingMandatorySource(string relativePath)
    {
        var root = CreateRoot();
        var source = CreateSources(root);
        File.Delete(Path.Combine(source, relativePath));

        Assert.Throws<FileNotFoundException>(() => DictionaryPackageCompiler.BuildDistribution(source, Path.Combine(root, "release")));
    }

    [Fact]
    public void IntegrationPreflightRejectsMissingShippedShape()
    {
        var root = CreateRoot();
        var output = Path.Combine(root, "release");
        DefaultDictionaryPackageBuilder.Build(CreateSources(root), output);
        File.Delete(Path.Combine(output, "Dictionaries", "Shape", "Moqi", "shapes.bin"));

        Assert.Contains("shapes.bin", IntegrationTestRunner.VerifyHostDictionaryPackages(output));
    }

    private static string CreateSources(string root)
    {
        var sourceDirectory = Path.Combine(root, "sources");
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "phonetic"));
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "shape"));
        Directory.CreateDirectory(Path.Combine(sourceDirectory, "symbols"));
        File.WriteAllText(Path.Combine(sourceDirectory, "phonetic", "sewzc-default.phonetic.tsv"), "你好\tni hao\t100\n你\tni\t90");
        XiaoXiImeProjectTerms.WriteTo(Path.Combine(sourceDirectory, XiaoXiImeProjectTerms.OutputRelativePath));
        File.WriteAllText(Path.Combine(sourceDirectory, "shape", "sewzc-moqi.shape.tsv"), "你\trb\t亻尔");
        File.WriteAllText(Path.Combine(sourceDirectory, "symbols", "sewzc-default.symbols.tsv"), "/xh\t★\t☆");
        return sourceDirectory;
    }

    private static string CreateRoot() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
        "XiaoXiIme.Cli.Tests", Guid.NewGuid().ToString("N"))).FullName;
}
