using System.Globalization;
using System.Resources;

namespace GraphStudio;

internal static class Strings
{
    private static readonly ResourceManager Resources = new("GraphStudio.Strings", typeof(Strings).Assembly);

    internal static string Get(string key) => Resources.GetString(key) ?? throw new ArgumentException(key, nameof(key));
    internal static string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
