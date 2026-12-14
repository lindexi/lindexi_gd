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
    public void WhenRebuildingCffCharacterMapThenSignatureAndOutlineTableArePreserved()
    {
        // Only the table directory and head fields used by KeepOnly are needed here.
        byte[] font = [.. Convert.FromHexString(
            "4F54544F0003002000010010" +
            "43464620000000000000003C00000004" +
            "636D6170000000000000004000000004" +
            "68656164000000000000004400000036" +
            "0100040400000000"), .. new byte[54]];

        byte[] result = TrueTypeCharacterMap.KeepOnly(font, new Dictionary<int, ushort> { [65] = 1 }, false);
        var tables = TrueTypeCharacterMap.ReadTables(result);

        Assert.Equal((".otf", "01000404"),
            (TrueTypeCharacterMap.GetExtension(result), Convert.ToHexString(tables[0x43464620].Span)));
    }

    [Fact]
    public void WhenOpenTypeHasNoCffTableThenItIsRejected()
    {
        byte[] font = Convert.FromHexString("4F54544F0000000000000000");

        Assert.Throws<InvalidDataException>(() => TrueTypeCharacterMap.ReadTables(font));
    }

    [Fact]
    public void WhenOpenTypeHasCff2ThenItIsNotTreatedAsStaticCff()
    {
        byte[] font = Convert.FromHexString("4F54544F000100100000000043464632000000000000001C0000000102");

        Assert.Throws<NotSupportedException>(() => TrueTypeCharacterMap.ReadTables(font));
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
