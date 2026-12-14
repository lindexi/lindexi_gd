using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FontCoverageViewer;

public partial class MainWindow : Window
{
    private const int PageSize = 256;
    private IReadOnlyList<UnicodeRange>? _ranges;
    private string? _sourcePath;
    private int _pageIndex;

    public MainWindow() => InitializeComponent();

    private async void OpenFont_ClickAsync(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "字体文件 (*.ttf;*.otf)|*.ttf;*.otf",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string path = dialog.FileName;
        OpenFontButton.IsEnabled = ExportSubsetButton.IsEnabled = false;
        try
        {
            var ranges = await Task.Run(() => DirectWriteFont.ReadUnicodeRanges(path));
            _sourcePath = path;
            _ranges = ranges;
            var rows = ranges.Select(range => new RangeRow(range)).ToArray();
            RangeGrid.ItemsSource = rows;
            if (rows.Length != 0)
                RangeGrid.SelectedIndex = 0;
            FontStatus.Text = $"{Path.GetFileName(path)}：{rows.Length:N0} 个范围，{rows.Sum(row => row.Count):N0} 个字符。";
            UpdateInputResults();
            ApplySampleFont(path);
        }
        catch (COMException ex)
        {
            MessageBox.Show(this, $"无法读取字体（0x{ex.HResult:X8}）：{ex.Message}", "读取字体失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(this, ex.Message, "读取字体失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            OpenFontButton.IsEnabled = true;
            ExportSubsetButton.IsEnabled = _sourcePath is not null;
        }
    }

    private void ApplySampleFont(string path)
    {
        try
        {
            var file = new Uri(path, UriKind.Absolute);
            var source = new GlyphTypeface(file);
            foreach (string name in source.FamilyNames.Values.Concat(source.Win32FamilyNames.Values).Distinct())
            {
                var family = new FontFamily($"{file.AbsoluteUri}#{name.Replace(",", ",,")}");
                var typeface = new Typeface(family, source.Style, source.Weight, source.Stretch);
                // WPF can silently resolve a missing family to a system font.
                if (!typeface.TryGetGlyphTypeface(out var resolved) ||
                    !string.Equals(resolved.FontUri.LocalPath, file.LocalPath, StringComparison.OrdinalIgnoreCase) ||
                    resolved.Weight != source.Weight || resolved.StyleSimulations != StyleSimulations.None)
                    continue;

                SampleText.FontFamily = family;
                SampleText.FontWeight = source.Weight;
                SampleText.FontStyle = source.Style;
                SampleText.FontStretch = source.Stretch;
                FontStatus.Text += $" 预览：{name}（字重 {source.Weight.ToOpenTypeWeight()}）。";
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or NotSupportedException or COMException)
        {
            System.Diagnostics.Trace.TraceWarning("无法预览字体：{0}", ex.Message);
        }

        SampleText.ClearValue(Control.FontFamilyProperty);
        SampleText.ClearValue(Control.FontWeightProperty);
        SampleText.ClearValue(Control.FontStyleProperty);
        SampleText.ClearValue(Control.FontStretchProperty);
        FontStatus.Text += " 无法匹配所选字体，输入框使用微软雅黑。";
    }

    private async void ExportSubset_ClickAsync(object sender, RoutedEventArgs e)
    {
        if (_sourcePath is not { } sourcePath)
            return;

        string extension;
        try
        {
            using var stream = File.OpenRead(sourcePath);
            byte[] header = new byte[4];
            await stream.ReadExactlyAsync(header);
            extension = TrueTypeCharacterMap.GetExtension(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "导出字体失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存 GB2312 字体子集（请使用新文件名）",
            Filter = $"字体文件 (*{extension})|*{extension}",
            DefaultExt = extension,
            FileName = $"{Path.GetFileNameWithoutExtension(sourcePath)}-GB2312{extension}",
            InitialDirectory = Path.GetDirectoryName(sourcePath),
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string destinationPath = dialog.FileName;
        OpenFontButton.IsEnabled = ExportSubsetButton.IsEnabled = false;
        string previousStatus = FontStatus.Text;
        FontStatus.Text = "正在裁剪并验证字体…";
        try
        {
            if (File.Exists(destinationPath))
                throw new IOException("请选择新的文件名，导出不会覆盖已有文件。");
            var result = await Task.Run(() => FontSubsetExporter.Export(sourcePath, destinationPath));
            ShowSubsetResult(destinationPath, result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or COMException or NotSupportedException or DecoderFallbackException or DllNotFoundException or EntryPointNotFoundException)
        {
            MessageBox.Show(this, ex.Message, "导出字体失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            FontStatus.Text = previousStatus;
            OpenFontButton.IsEnabled = ExportSubsetButton.IsEnabled = true;
        }
    }

    private void ShowSubsetResult(string path, SubsetResult result)
    {
        string summary = $"已保存：{path}\n保留 {result.KeptCount:N0} 个字符，原字体缺少 {result.Missing.Count:N0} 个。\n"
            + $"文件大小：{result.SourceBytes:N0} → {result.OutputBytes:N0} 字节。";
        if (result.Missing.Count == 0)
        {
            MessageBox.Show(this, summary, "子集导出完成", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var panel = new DockPanel { Margin = new Thickness(12) };
        var header = new TextBlock { Text = summary + "\n\n缺失字符（可复制）：", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = string.Join("  ", result.Missing.Select(codePoint =>
            {
                var row = CharacterRow.FromRune(new Rune(codePoint));
                return $"{row.Character} {row.CodePoint}";
            }))
        });
        new Window
        {
            Owner = this, Title = "子集导出完成", Content = panel, Width = 600, Height = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        }.ShowDialog();
    }

    private void RangeGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _pageIndex = 0;
        UpdateCharacterPage();
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e)
    {
        _pageIndex--;
        UpdateCharacterPage();
    }

    private void NextPage_Click(object sender, RoutedEventArgs e)
    {
        _pageIndex++;
        UpdateCharacterPage();
    }

    private void UpdateCharacterPage()
    {
        if (RangeGrid.SelectedItem is not RangeRow row)
        {
            CharacterGrid.ItemsSource = null;
            PageStatus.Text = string.Empty;
            PreviousPageButton.IsEnabled = NextPageButton.IsEnabled = false;
            return;
        }

        int pageCount = (row.Count + PageSize - 1) / PageSize;
        int offset = _pageIndex * PageSize;
        int length = Math.Min(PageSize, row.Count - offset);
        CharacterGrid.ItemsSource = Enumerable.Range((int)row.Range.First + offset, length)
            .Select(value => CharacterRow.FromRune(new Rune(value)))
            .ToArray();
        PageStatus.Text = $"第 {_pageIndex + 1:N0} / {pageCount:N0} 页";
        PreviousPageButton.IsEnabled = _pageIndex > 0;
        NextPageButton.IsEnabled = _pageIndex + 1 < pageCount;
    }

    private void SampleText_TextChanged(object sender, TextChangedEventArgs e) => UpdateInputResults();

    private void UpdateInputResults()
    {
        if (_ranges is not { } ranges)
            return;

        var supported = new List<CharacterRow>();
        var unsupported = new List<CharacterRow>();
        var seen = new HashSet<Rune>();
        foreach (var rune in SampleText.Text.EnumerateRunes())
        {
            if (seen.Add(rune))
                (Contains(ranges, (uint)rune.Value) ? supported : unsupported).Add(CharacterRow.FromRune(rune));
        }
        SupportedGrid.ItemsSource = supported;
        UnsupportedGrid.ItemsSource = unsupported;
    }

    private static bool Contains(IReadOnlyList<UnicodeRange> ranges, uint value)
    {
        int low = 0, high = ranges.Count - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            var range = ranges[middle];
            if (value < range.First)
                high = middle - 1;
            else if (value > range.Last)
                low = middle + 1;
            else
                return true;
        }
        return false;
    }

    private sealed record RangeRow(UnicodeRange Range)
    {
        public string FirstCodePoint => $"U+{Range.First:X4}";
        public string LastCodePoint => $"U+{Range.Last:X4}";
        public int Count => (int)(Range.Last - Range.First + 1);
    }

    private sealed record CharacterRow(string Character, string CodePoint)
    {
        internal static CharacterRow FromRune(Rune rune)
        {
            string display = Rune.GetUnicodeCategory(rune) switch
            {
                UnicodeCategory.SpaceSeparator => "（空格）",
                UnicodeCategory.Control => "（控制字符）",
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => "（不可见字符）",
                UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark => $"\u25CC{rune}",
                _ => rune.ToString()
            };
            return new CharacterRow(display, $"U+{rune.Value:X4}");
        }
    }
}
