using System.Globalization;
using System.IO;
using System.Windows.Data;
using VirtualFileExplorer.Core;

namespace VirtualFileExplorer.Views;

/// <summary>将 Core 条目快照格式化为 WPF 显示文本。</summary>
public sealed class EntryDisplayConverter : IValueConverter
{
    private static readonly string[] SizeUnits = { "B", "KB", "MB", "GB", "TB" };

    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not VirtualFileSystemEntry entry)
        {
            return string.Empty;
        }

        return (parameter as string) switch
        {
            "Name" => GetDisplayName(entry),
            "Type" => GetDisplayType(entry),
            "Icon" => entry is VirtualFolderInfo ? FileIconGlyphHelper.FolderGlyph : FileIconGlyphHelper.GetFileGlyph(Path.GetExtension(entry.Name)),
            "Size" => entry is VirtualFileInfo { Length: long length } ? FormatSize(length, culture) : string.Empty,
            "ModifiedTime" => entry.LastWriteTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", culture) ?? string.Empty,
            _ => string.Empty,
        };
    }

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();

    internal static string GetDisplayName(VirtualFileSystemEntry entry) => entry is VirtualFolderInfo folder ? folder.DisplayName : entry.Name;

    internal static string GetDisplayType(VirtualFileSystemEntry entry)
    {
        if (entry is VirtualFolderInfo)
        {
            return ExplorerMessages.Get("FolderType");
        }

        var extension = Path.GetExtension(entry.Name).TrimStart('.');
        return extension.Length == 0 ? ExplorerMessages.Get("FileType") : ExplorerMessages.Format("ExtensionType", extension.ToUpperInvariant());
    }

    private static string FormatSize(long length, CultureInfo culture)
    {
        var value = (double)length;
        var unit = 0;
        while (value >= 1024 && unit < SizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(unit == 0 ? "0" : "0.##", culture) + " " + SizeUnits[unit];
    }
}
