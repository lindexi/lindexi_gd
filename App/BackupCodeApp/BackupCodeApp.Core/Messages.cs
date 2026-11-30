using System.Resources;

namespace BackupCodeApp.Core;

internal static class Messages
{
    private static readonly ResourceManager Resources = new(typeof(Messages).FullName!, typeof(Messages).Assembly);

    internal static string Get(string key) => Resources.GetString(key) ?? key;
}
