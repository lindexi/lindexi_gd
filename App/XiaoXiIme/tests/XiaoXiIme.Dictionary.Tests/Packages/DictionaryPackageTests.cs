using System.Text.Json.Nodes;

namespace XiaoXiIme.Dictionary.Tests;

public class DictionaryPackageTests
{
    [Fact]
    public void SharedDirectoryContainsOnlyCanonicalDataAndSymbols()
    {
        var path = Compile();

        Assert.Equal(new[] { "lexicon.bin", "manifest.json", "symbols.bin" },
            Directory.GetFiles(path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("ni", ImeDictionaryMatchMode.Exact, "single")]
    [InlineData("ni h", ImeDictionaryMatchMode.ExactAndPrefix, "phrase")]
    [InlineData("ni hao", ImeDictionaryMatchMode.Exact, "phrase")]
    public void QueriesCanonicalReadings(string input, ImeDictionaryMatchMode matchMode, string expected)
    {
        var dictionary = DictionaryPackageLoader.Load(Compile(), "xiaoheDoublePinyin");

        Assert.Equal(expected, Assert.Single(dictionary.Query(new(input, MatchMode: matchMode))).Text);
    }

    [Theory]
    [InlineData("xian", "single syllable")]
    [InlineData("xi an", "two syllables")]
    [InlineData(" XI  AN ", "two syllables")]
    public void ExactLookupPreservesSyllableBoundaryInBothDictionaries(string input, string text)
    {
        var compiled = DictionaryPackageLoader.Load(Compile());
        var lexicon = compiled.GetLexicon();
        var extra = new ImePhoneticEntry[] { new("single syllable", "xian", 1), new("two syllables", "xi an", 1) };
        var canonical = lexicon with { Entries = extra };
        var path = Path.Combine(Path.GetTempPath(), "CanonicalBoundary", Guid.NewGuid().ToString("N"));
        DictionaryPackageCompiler.CompileLexicon(canonical, path);
        var query = new ImeDictionaryQuery(input);

        Assert.Equal(new[] { text, text }, new IImeDictionary[] { new InMemoryImeDictionary(canonical), DictionaryPackageLoader.Load(path) }
            .Select(dictionary => Assert.Single(dictionary.Query(query)).Text));
    }

    [Fact]
    public void SharedSymbolsAreAvailableThroughDoublePinyin()
    {
        var dictionary = DictionaryPackageLoader.Load(Compile(), "naturalCodeDoublePinyin");

        Assert.Equal("symbol", Assert.Single(dictionary.QuerySymbols("/s")).Text);
    }

    [Fact]
    public void ShapeDataIsReadOnlyForDoublePinyin()
    {
        var path = Compile();
        var shape = Path.GetFullPath(Path.Combine(path, "..", "Shape", "Moqi"));
        DictionaryPackageCompiler.CompileShape([new("single", "ab", "fixture")], shape);

        Assert.Equal(new[] { 0, 1 }, new[] { "fullPinyin", "xiaoheDoublePinyin" }
            .Select(scheme => DictionaryPackageLoader.Load(path, scheme).QueryShape("a").Count));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(999)]
    public void RejectsOtherPackageFormats(int version)
    {
        var path = Compile();
        var manifest = Path.Combine(path, "manifest.json");
        var content = JsonNode.Parse(File.ReadAllText(manifest))!.AsObject();
        content["formatVersion"] = version;
        File.WriteAllText(manifest, content.ToJsonString());

        Assert.Throws<DictionaryPackageException>(() => DictionaryPackageLoader.Load(path));
    }

    [Fact]
    public void RejectsMissingSharedShard()
    {
        var path = Compile();
        File.Delete(Path.Combine(path, "lexicon.bin"));

        Assert.Throws<DictionaryPackageException>(() => DictionaryPackageLoader.Load(path));
    }

    [Fact]
    public void RejectsTruncatedSharedShard()
    {
        var path = Compile();
        File.WriteAllBytes(Path.Combine(path, "lexicon.bin"), [0]);

        Assert.Throws<DictionaryPackageException>(() => DictionaryPackageLoader.Load(path));
    }

    [Fact]
    public void RejectsShardPathOutsideSharedDirectory()
    {
        var path = Compile();
        var manifest = Path.Combine(path, "manifest.json");
        var content = JsonNode.Parse(File.ReadAllText(manifest))!;
        content["shards"]![0]!["path"] = "../lexicon.bin";
        File.WriteAllText(manifest, content.ToJsonString());

        Assert.Throws<DictionaryPackageException>(() => DictionaryPackageLoader.Inspect(path));
    }

    private static string Compile()
    {
        var root = Path.Combine(Path.GetTempPath(), "XiaoXiIme.Dictionary.Tests", Guid.NewGuid().ToString("N"));
        var path = DictionaryPackageLocations.GetDistributionPackageDirectory(root);
        DictionaryPackageCompiler.Compile([new("single", "ni", 20), new("phrase", "ni hao", 40)], path,
            symbolEntries: [new("/s", ["symbol"])]);
        return path;
    }
}
