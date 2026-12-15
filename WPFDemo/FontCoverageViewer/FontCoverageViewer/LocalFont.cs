using System.Windows.Controls;
using System.Windows.Media;

namespace FontCoverageViewer;

internal static class LocalFont
{
    internal static GlyphTypeface? Apply(string path, TextBox target, out string familyName)
    {
        var file = new Uri(path, UriKind.Absolute);
        var source = new GlyphTypeface(file);
        foreach (string name in source.FamilyNames.Values.Concat(source.Win32FamilyNames.Values).Distinct())
        {
            var family = new FontFamily($"{file.AbsoluteUri}#{name.Replace(",", ",,")}");
            var typeface = new Typeface(family, source.Style, source.Weight, source.Stretch);
            // WPF can silently resolve a missing family to a system font.
            if (!typeface.TryGetGlyphTypeface(out var resolved) ||
                !string.Equals(resolved.FontUri.LocalPath, file.LocalPath, StringComparison.OrdinalIgnoreCase) ||
                resolved.Weight != source.Weight || resolved.StyleSimulations != StyleSimulations.None)
                continue;

            target.FontFamily = family;
            target.FontWeight = source.Weight;
            target.FontStyle = source.Style;
            target.FontStretch = source.Stretch;
            familyName = name;
            return resolved;
        }

        familyName = string.Empty;
        return null;
    }
}
