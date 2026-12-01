using System.Globalization;
using System.Resources;

namespace FourierLab;

internal static class LabText
{
    private static readonly ResourceManager Resources = new("FourierLab.Strings", typeof(LabText).Assembly);

    internal static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    internal static string Format(string name, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(name), args);
}
