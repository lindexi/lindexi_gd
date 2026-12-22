using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FolderSync.Core;

namespace FolderSync;

internal sealed class IndentConverter : IValueConverter
{
    object IValueConverter.Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is SyncItem item ? new Thickness(Math.Max(0, item.Path.Depth - 1) * 16, 0, 0, 0) : default(Thickness);

    object IValueConverter.ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
