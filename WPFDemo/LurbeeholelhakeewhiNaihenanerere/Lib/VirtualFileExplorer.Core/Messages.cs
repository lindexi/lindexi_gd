using System.Globalization;
using System.Resources;

namespace VirtualFileExplorer.Core;

internal static class Messages
{
    private static readonly ResourceManager Resources = new("VirtualFileExplorer.Core.Messages", typeof(Messages).Assembly);

    internal static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    internal static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
