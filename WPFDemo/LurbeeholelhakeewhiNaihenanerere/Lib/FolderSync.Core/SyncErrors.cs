using System.Globalization;
using System.Resources;
using VirtualFileExplorer.Core;

namespace FolderSync.Core;

internal static class SyncErrors
{
    private static readonly ResourceManager Messages = new("FolderSync.Core.SyncMessages", typeof(SyncErrors).Assembly);

    internal static IOException Changed(VirtualPath path) => new(Format(nameof(Changed), path));
    internal static IOException DuplicateName(VirtualPath path) => new(Format(nameof(DuplicateName), path));

    private static string Format(string key, VirtualPath path) =>
        string.Format(CultureInfo.CurrentCulture, Messages.GetString(key) ?? key, path);
}
