using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace FourierTokens;

public sealed class PairDataTests
{
    [Fact]
    public void ReadRejectsOversizedUnknownFieldBeforeParsing()
    {
        string path = ManifestPath();
        byte[] bytes = Encoding.UTF8.GetBytes("{\"unknown\":\"" + new string('\u00E9', PairData.MaxLineBytes / 2));
        File.WriteAllBytes(path, bytes);

        var error = Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());

        Assert.Contains("byte limit", error.Message);
    }

    [Fact]
    public void ReadAcceptsExactByteLimitWithBomAndCrLf()
    {
        string path = ManifestPath();
        var encoding = new UTF8Encoding(true);
        string row = Row(-0.5f);
        int padding = PairData.MaxLineBytes - encoding.GetPreamble().Length - encoding.GetByteCount(row) - 1;
        File.WriteAllText(path, row + new string(' ', padding) + "\r\n", encoding);

        var sample = Assert.Single(PairData.Read(path, 10, 10));

        Assert.Equal(-0.5f, sample.Coefficients[0]);
    }

    [Fact]
    public void SplitRejectsTooManyTokensEvenWithinByteLimit()
    {
        string path = ManifestPath();
        int[] tokens = new int[PairData.MaxTokenCount + 1];
        File.WriteAllText(path, Row(0.5f, tokens));

        var error = Assert.Throws<InvalidDataException>(() => DatasetSplit.Split(path, Path.ChangeExtension(path, null), 42));

        Assert.Contains("tokenIds", error.Message);
    }

    [Theory]
    [InlineData(-2.01f)]
    [InlineData(2.01f)]
    [InlineData(float.MaxValue)]
    public void ReadRejectsOutOfBoundsCoefficients(float value)
    {
        string path = ManifestPath();
        File.WriteAllText(path, Row(value));

        var error = Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());

        Assert.Contains("[-2, 2]", error.Message);
    }

    [Theory]
    [InlineData(-2f)]
    [InlineData(2f)]
    public void ReadAcceptsCoefficientBounds(float value)
    {
        string path = ManifestPath();
        File.WriteAllText(path, Row(value));

        var sample = Assert.Single(PairData.Read(path, 10, 10));

        Assert.Equal(value, sample.Coefficients[0]);
    }

    [Theory]
    [InlineData("NUL.png")]
    [InlineData("../escape.png")]
    [InlineData("./")]
    [InlineData("image.png:stream")]
    public void ReadRejectsNonregularImagePaths(string contourImage)
    {
        string path = ManifestPath();
        File.WriteAllText(path, ImageRow(contourImage));

        Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());
    }

    [Fact]
    public void ReadRejectsInvalidUtf8InAnUnknownField()
    {
        string path = ManifestPath();
        byte[] prefix = Encoding.UTF8.GetBytes(Row(0.5f)[..^1] + ",\"unknown\":\"");
        File.WriteAllBytes(path, [.. prefix, 0xFF, (byte)'"', (byte)'}']);

        var error = Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());

        Assert.Contains("not valid UTF-8", error.Message);
    }

    [Theory]
    [InlineData(@"\\.\NUL")]
    [InlineData(@"\\?\GLOBALROOT\Device\Null")]
    public void ReadRejectsDeviceNamespaceAsManifest(string path)
    {
        Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());
    }

    [Fact]
    public void ReadRejectsDirectoryAsManifest()
    {
        string directory = Directory.CreateTempSubdirectory("pair-data-").FullName;

        Assert.Throws<InvalidDataException>(() => PairData.Read(directory, 10, 10).ToArray());
    }

    [Fact]
    public void ReadRejectsOversizedImageBeforeProcessingForeground()
    {
        string path = ManifestPath();
        const int width = 4097, height = 4096;
        WriteImage(Path.Combine(Path.GetDirectoryName(path)!, "large.png"), width, height, PixelFormats.BlackWhite,
            (width + 7) / 8, new byte[((width + 7) / 8) * height]);
        File.WriteAllText(path, ImageRow("large.png"));

        var error = Assert.Throws<InvalidDataException>(() => PairData.Read(path, 10, 10).ToArray());

        Assert.Contains("4097x4096", error.Message);
    }

    [Fact]
    public void ReadAcceptsSmallContourImage()
    {
        string path = ManifestPath();
        const int size = 32;
        byte[] pixels = new byte[size * size];
        for (int y = 8; y < 24; y++)
        {
            Array.Fill(pixels, (byte)255, y * size + 8, 16);
        }

        WriteImage(Path.Combine(Path.GetDirectoryName(path)!, "small.png"), size, size, PixelFormats.Gray8, size, pixels);
        File.WriteAllText(path, ImageRow("small.png"));

        var sample = Assert.Single(PairData.Read(path, 10, 10));

        Assert.Equal(0.5f, sample.Coefficients[0], 4);
    }

    private static void WriteImage(string path, int width, int height, PixelFormat format, int stride, byte[] pixels)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride)));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static string ManifestPath() => Path.Combine(Directory.CreateTempSubdirectory("pair-data-").FullName, "pairs.jsonl");

    private static string Row(float value, int[]? tokens = null) => JsonSerializer.Serialize(new
    {
        id = "pair", groupId = "group", tokenIds = tokens ?? [1], coefficients = Enumerable.Repeat(value, 98)
    });

    private static string ImageRow(string contourImage) => JsonSerializer.Serialize(new { id = "pair", groupId = "group", tokenIds = new[] { 1 }, contourImage });
}
