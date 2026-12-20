using System.Buffers.Binary;
using Xunit;

namespace FontCoverageViewer.Tests;

public class VariableFontSubsetTests
{
    [Theory]
    [InlineData(0x77676874u, 100, 700, 900, 400)]
    [InlineData(0x77647468u, 75, 125, 150, 100)]
    [InlineData(0x6974616Cu, 0, 1, 1, 0)]
    [InlineData(0x736C6E74u, -15, -10, 0, 0)]
    [InlineData(0x6F70737Au, 8, 14, 72, 14)]
    public void WhenAxisExistsThenRegularCoordinatesOverrideOnlyStandardStyleAxes(uint tag, int min, int defaultValue, int max, float expected)
    {
        byte[] fvar = CreateAxis(tag, min, defaultValue, max);

        var axes = VariableFontSubset.ReadRegularAxes(fvar, CreateRegularOs2());

        Assert.Equal(expected, axes[tag]);
    }

    [Fact]
    public void WhenRegularWeightIsOutsideAxisRangeThenExportDoesNotSubstituteAnotherWeight()
    {
        byte[] fvar = CreateAxis(0x77676874u, 500, 600, 900);

        Assert.Throws<InvalidDataException>(() => VariableFontSubset.ReadRegularAxes(fvar, CreateRegularOs2()));
    }

    [Fact]
    public void WhenExportingBahnschriftThenNuGetRuntimeCreatesAStaticRegularSubset()
    {
        string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "bahnschrift.ttf");
        string directory = Directory.CreateTempSubdirectory("font-coverage-variable-").FullName;
        string destination = Path.Combine(directory, "subset.ttf");
        Assert.Contains(TrueTypeCharacterMap.FvarTag, TrueTypeCharacterMap.ReadTables(File.ReadAllBytes(source)).Keys);

        FontSubsetExporter.Export(source, destination);
        var tables = TrueTypeCharacterMap.ReadTables(File.ReadAllBytes(destination));
        var os2 = tables[TrueTypeCharacterMap.Os2Tag].Span;

        Assert.Equal((false, 400, 5, true),
            (tables.ContainsKey(TrueTypeCharacterMap.FvarTag),
             (int)BinaryPrimitives.ReadUInt16BigEndian(os2[4..]),
             (int)BinaryPrimitives.ReadUInt16BigEndian(os2[6..]),
             DirectWriteFont.ReadGlyphIndices(destination, [0x41])[0] != 0));
    }

    private static byte[] CreateAxis(uint tag, int min, int defaultValue, int max)
    {
        byte[] fvar = new byte[36];
        BinaryPrimitives.WriteUInt32BigEndian(fvar, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(4), 16);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(fvar.AsSpan(10), 20);
        BinaryPrimitives.WriteUInt32BigEndian(fvar.AsSpan(16), tag);
        BinaryPrimitives.WriteInt32BigEndian(fvar.AsSpan(20), min << 16);
        BinaryPrimitives.WriteInt32BigEndian(fvar.AsSpan(24), defaultValue << 16);
        BinaryPrimitives.WriteInt32BigEndian(fvar.AsSpan(28), max << 16);
        return fvar;
    }

    private static byte[] CreateRegularOs2()
    {
        byte[] os2 = new byte[64];
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(4), 400);
        BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(6), 5);
        return os2;
    }
}
