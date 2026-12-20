using System.Windows.Media;

namespace FontCoverageViewer;

internal sealed record GlyphMeasurement(char Character, double? Width, double? Height, double? WidthRatio, double? HeightRatio)
{
    internal static GlyphMeasurement Measure(GlyphTypeface font, char character, double size)
    {
        if (!font.CharacterToGlyphMap.TryGetValue(character, out ushort index) || index == 0)
            return new(character, null, null, null, null);

        var bounds = font.GetGlyphOutline(index, size, size).Bounds;
        if (bounds.IsEmpty)
            return new(character, 0, 0, 0, 0);

        return new(character, bounds.Width, bounds.Height, bounds.Width / size, bounds.Height / size);
    }
}
