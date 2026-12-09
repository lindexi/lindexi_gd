using Xunit;

namespace FontCoverageViewer.Tests;

public class FontSubsetExporterTests
{
    [Fact]
    public void WhenUsingGb2312PresetThenItIncludesAll6763HanCharacters()
    {
        var codePoints = Gb2312Repertoire.Create();

        Assert.Equal(6763, codePoints.Count(codePoint => codePoint is >= 0x4E00 and <= 0x9FFF));
    }

    [Theory]
    [InlineData(0x20u)]
    [InlineData(0x41u)]
    [InlineData(0x7Eu)]
    [InlineData(0x3002u)]
    [InlineData(0xFF0Cu)]
    public void WhenUsingGb2312PresetThenItIncludesBasicNonHanCharacters(uint codePoint)
    {
        Assert.Contains(codePoint, Gb2312Repertoire.Create());
    }

    [Fact]
    public void WhenExportingWindowsConsolasThenOutputExcludesCharactersOutsidePreset()
    {
        string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consola.ttf");
        string directory = Directory.CreateTempSubdirectory("font-coverage-").FullName;
        string destination = Path.Combine(directory, "subset.ttf");
        uint[] codePoints = [0x41, 0x00E9, 0x4E2D];
        ushort[] original = DirectWriteFont.ReadGlyphIndices(source, codePoints);
        Assert.NotEqual((ushort)0, original[1]);

        FontSubsetExporter.Export(source, destination);
        ushort[] actual = DirectWriteFont.ReadGlyphIndices(destination, codePoints);

        Assert.Equal(new[] { true, false, original[2] != 0 }, actual.Select(glyph => glyph != 0));
    }
}
