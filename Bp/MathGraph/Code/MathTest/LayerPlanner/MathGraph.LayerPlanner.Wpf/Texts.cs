using System.Globalization;
using System.Resources;

namespace MathGraph.LayerPlanner.Wpf;

internal static class Texts
{
    private static readonly ResourceManager Messages = new("MathGraph.LayerPlanner.Wpf.Messages", typeof(Texts).Assembly);

    internal static string Get(string key, params object[] arguments)
    {
        var message = Messages.GetString(key) ?? throw new InvalidOperationException(key);
        return arguments.Length == 0 ? message : string.Format(CultureInfo.CurrentCulture, message, arguments);
    }
}