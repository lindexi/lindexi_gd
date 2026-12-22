using System.Globalization;
using System.Windows.Data;
using VirtualFileExplorer.Core;

namespace FolderSync;

internal sealed class SyncPathDisplay : IValueConverter
{
    internal static string Format(VirtualPath path) => path.IsRoot ? string.Empty : path.ToString()[2..].Replace('/', '\\');

    object IValueConverter.Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is VirtualPath path ? Format(path) : string.Empty;

    object IValueConverter.ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
