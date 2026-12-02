using System.Globalization;
using System.Resources;

namespace Hybrid.PlayerDemo;

internal static class Strings
{
    private static readonly ResourceManager Resources = new("Hybrid.PlayerDemo.Strings", typeof(Strings).Assembly);

    internal static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    internal static string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
