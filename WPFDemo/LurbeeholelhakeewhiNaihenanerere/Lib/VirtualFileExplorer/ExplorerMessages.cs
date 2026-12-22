using System.Globalization;
using System.IO;
using System.Resources;
using System.Security;

namespace VirtualFileExplorer;

internal static class ExplorerMessages
{
    private static readonly ResourceManager Resources = new("VirtualFileExplorer.ExplorerMessages", typeof(ExplorerMessages).Assembly);

    internal static string Get(string key) => Resources.GetString(key) ?? throw new InvalidOperationException(key);

    internal static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    internal static bool IsFileOperationError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or SecurityException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException;
}
