using System.Globalization;
using System.Resources;

namespace FourierEpicycles.Wpf;

internal static class EpicycleText
{
    private static readonly ResourceManager Resources = new("FourierEpicycles.Wpf.Strings", typeof(EpicycleText).Assembly);

    internal static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name;
}
