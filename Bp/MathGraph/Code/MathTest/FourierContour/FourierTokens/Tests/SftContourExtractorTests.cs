using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace FourierTokens;

public sealed class SftContourExtractorTests
{
    private const string Request = "Generate SVG code for a closed shape.";
    private const string Circle = "<svg width='100' height='100'><circle cx='50' cy='50' r='40'/></svg>";

    [Fact]
    public void ExtractsRealTokenizerIdsAndNormalizedCircleWithRawSourceIndex()
    {
        var (source, output) = Paths();
        var tokenizer = LoadTokenizer();
        string skipped = "{\"conversations\":[]}";
        string row = Record(("user", Request), ("assistant", Circle)).Replace("\\u003C", "<", StringComparison.Ordinal);
        var utf8 = new UTF8Encoding(true);
        File.WriteAllText(source, skipped + "\r\n" + row + "\r\n", utf8);

        var stats = SftContourExtractor.Extract(source, output, tokenizer, 128);

        Assert.Equal(1, stats.Written);
        Assert.Equal(1, stats.CandidateLines);
        Assert.Equal(new FileInfo(source).Length, stats.BytesRead);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source))), stats.SourceSha256);
        Assert.Equal(tokenizer.Identity, stats.TokenizerIdentity);
        var pair = Assert.Single(PairData.Read(output, tokenizer.VocabularySize, 128));
        Assert.Equal(tokenizer.Encode(Request), pair.TokenIds);
        Assert.Equal(98, pair.Coefficients.Length);
        Assert.Equal(0.5f, pair.Coefficients[0], 5);
        Assert.Equal(0.5f, pair.Coefficients[1], 5);
        Assert.Equal(0.4f, pair.Coefficients[3], 4);
        Assert.Equal(-0.4f, pair.Coefficients[4], 4);
        using var json = JsonDocument.Parse(File.ReadAllText(output));
        var provenance = json.RootElement.GetProperty("source");
        Assert.Equal(2, provenance.GetProperty("line").GetInt64());
        Assert.Equal(utf8.GetPreamble().Length + utf8.GetByteCount(skipped + "\r\n"), provenance.GetProperty("byteOffset").GetInt64());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(utf8.GetBytes(row + "\r"))), provenance.GetProperty("sha256").GetString());
    }

    [Fact]
    public void GroupsEquivalentTemplatesAcrossScalingTraversalAndElementTypes()
    {
        var (source, output) = Paths();
        File.WriteAllText(source, string.Join('\n',
            Record(("user", Request), ("assistant", "<rect x='10' y='20' width='60' height='30'/>")),
            Record(("user", Request), ("assistant", "<polygon points='120,60 120,0 0,0 0,60'/>")),
            Record(("user", Request), ("assistant", "<path d='m60 30v-30h-60v30z'/>")),
            Record(("user", Request), ("assistant", "<ellipse cx='30' cy='20' rx='30' ry='20'/>"))));
        var tokenizer = LoadTokenizer();

        SftContourExtractor.Extract(source, output, tokenizer, 128);

        var pairs = PairData.Read(output, tokenizer.VocabularySize, 128).ToArray();
        Assert.Equal(4, pairs.Length);
        Assert.Equal(pairs[0].GroupId, pairs[1].GroupId);
        Assert.Equal(pairs[0].GroupId, pairs[2].GroupId);
        Assert.NotEqual(pairs[0].GroupId, pairs[3].GroupId);
    }

    [Theory]
    [InlineData("<svg><circle r='1'/><rect width='2' height='2'/></svg>", "multipleShapes")]
    [InlineData("<path d='M0 0 L20 20 L20 0'/>", "openShape")]
    [InlineData("<path d='M0 0 L20 20 L20 0 Z M3 3 L4 4 Z'/>", "multipleOrTrailingSubpaths")]
    [InlineData("<svg><script/><rect width='2' height='2'/></svg>", "unsafeOrUnsupportedMarkup")]
    [InlineData("<!DOCTYPE svg SYSTEM 'https://example.invalid/test.dtd'><svg><circle r='1'/></svg>", "unsafeOrUnsupportedMarkup")]
    [InlineData("<svg><rect width='2' height='2' fill='url(https://example.invalid/test.svg)'/></svg>", "unsafeOrUnsupportedMarkup")]
    [InlineData("<svg><g transform='scale(2)'><rect width='2' height='2'/></g></svg>", "unsafeOrUnsupportedMarkup")]
    [InlineData("<svg><rect clip-path='url(#clip)' width='2' height='2'/></svg>", "unsafeOrUnsupportedMarkup")]
    [InlineData("<svg width='10' height='10'><circle cx='2' cy='5' r='4'/></svg>", "clippedContour")]
    [InlineData("<polygon points='0,0 10,10 0,10 10,0'/>", "selfIntersectingContour")]
    public void RejectsUnsupportedOrAmbiguousSvg(string svg, string reason)
    {
        var (source, output) = Paths();
        File.WriteAllText(source, Record(("user", Request), ("assistant", svg)));

        var stats = SftContourExtractor.Extract(source, output, LoadTokenizer(), 128);

        Assert.Equal(0, stats.Written);
        Assert.Equal(1, stats.Rejections[reason]);
    }

    [Theory]
    [InlineData("<svg width='200' height='100' viewBox='-50 -50 100 100'><path d='M-25 0 Q0-50 25 0 T-25 0 Z'/></svg>")]
    [InlineData("<svg width='200px' height='100px' viewBox='0 0 100 100' preserveAspectRatio='none'><rect x='20' y='20' width='60' height='60' rx='10'/></svg>")]
    public void AcceptsViewBoxAndClosedCurves(string svg)
    {
        var (source, output) = Paths();
        File.WriteAllText(source, Record(("user", Request), ("assistant", svg)));

        var stats = SftContourExtractor.Extract(source, output, LoadTokenizer(), 128);

        Assert.Equal(1, stats.Written);
    }

    [Fact]
    public void DoesNotPairAcrossContextOrOtherRoles()
    {
        var (source, output) = Paths();
        File.WriteAllText(source, Record(("user", Request), ("assistant", "Which dimensions?"),
            ("user", "请调整上述图并输出 SVG。"), ("assistant", Circle),
            ("user", Request), ("tool", "ignored"), ("assistant", Circle)));

        var stats = SftContourExtractor.Extract(source, output, LoadTokenizer(), 128);

        Assert.Equal(0, stats.Written);
        Assert.Equal(1, stats.Rejections["contextDependentOrEdit"]);
        Assert.Equal(1, stats.Rejections["noAdjacentUser"]);
    }

    [Fact]
    public void CancelledExtractionPreservesExistingOutput()
    {
        var (source, output) = Paths();
        File.WriteAllText(source, Record(("user", Request), ("assistant", Circle)));
        File.WriteAllText(output, "keep me");
        var tokenizer = LoadTokenizer();

        Assert.Throws<OperationCanceledException>(() => SftContourExtractor.Extract(source, output, tokenizer, 128,
            new CancellationToken(canceled: true)));

        Assert.Equal("keep me", File.ReadAllText(output));
    }

    [Fact]
    public void ResumesAtNextRecordAfterOversizedLine()
    {
        var (source, output) = Paths();
        string oversized = new('x', 2 * 1024 * 1024 + 1);
        string row = Record(("user", "Create an SVG icon that represents a circular badge."), ("assistant", Circle));
        File.WriteAllText(source, oversized + "\n" + row);

        var stats = SftContourExtractor.Extract(source, output, LoadTokenizer(), 128);

        Assert.Equal(1, stats.Written);
        Assert.Equal(1, stats.Rejections["recordTooLarge"]);
        using var json = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Equal(oversized.Length + 1, json.RootElement.GetProperty("source").GetProperty("byteOffset").GetInt64());
    }

    [Fact]
    public void SplitPreservesCompletePreparedSourceObjects()
    {
        var (source, manifest) = Paths();
        File.WriteAllLines(source,
        [
            Record(("user", Request), ("assistant", Circle)),
            Record(("user", "Generate SVG code for a rectangle."), ("assistant", "<rect width='60' height='30'/>")),
            Record(("user", "Generate SVG code for a triangle."), ("assistant", "<polygon points='0,30 15,0 60,30'/>"))
        ]);
        var tokenizer = LoadTokenizer();
        SftContourExtractor.Extract(source, manifest, tokenizer, 128);
        string splits = Path.Combine(Path.GetDirectoryName(manifest)!, "splits");

        DatasetSplit.Split(manifest, splits, 42);

        var expected = ReadSourceIndexes(File.ReadLines(manifest));
        var actual = ReadSourceIndexes(Directory.GetFiles(splits, "*.jsonl").SelectMany(File.ReadLines));
        Assert.Equal(3, expected.Length);
        Assert.Equal(expected, actual);
    }

    private static (string Id, string Source)[] ReadSourceIndexes(IEnumerable<string> lines) => lines.Select(line =>
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        return (Id: root.GetProperty("id").GetString()!, Source: root.GetProperty("source").GetRawText());
    }).OrderBy(pair => pair.Id, StringComparer.Ordinal).ToArray();

    private static string Record(params (string Role, string Content)[] turns) =>
        JsonSerializer.Serialize(new { conversations = turns.Select(turn => new { role = turn.Role, content = turn.Content }) });

    private static (string Source, string Output) Paths()
    {
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
        return (Path.Combine(directory, "input.jsonl"), Path.Combine(directory, "output.jsonl"));
    }

    private static CorpusTokenizer LoadTokenizer()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string model = Path.Combine(directory.FullName, "minimind_model");
            if (File.Exists(Path.Combine(model, "tokenizer.json"))) return new CorpusTokenizer(model);
        }
        throw new DirectoryNotFoundException("Could not locate minimind_model in the workspace.");
    }
}
