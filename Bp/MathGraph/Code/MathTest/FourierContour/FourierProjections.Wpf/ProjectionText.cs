using System.Globalization;
using System.Resources;

namespace FourierProjections.Wpf;

internal static class ProjectionText
{
    private static readonly ResourceManager Resources = new("FourierProjections.Wpf.Strings", typeof(ProjectionText).Assembly);

    internal static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    internal static string Format(string name, params object[] values) => string.Format(CultureInfo.CurrentCulture, Get(name), values);
}
