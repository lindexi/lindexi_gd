using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FontCoverageViewer;

internal partial class FontMetricsWindow : Window
{
    private GlyphTypeface? _font;

    internal FontMetricsWindow(string? path)
    {
        InitializeComponent();
        InstalledFonts.ItemsSource = Fonts.SystemFontFamilies.OrderBy(f => f.Source).ToArray();
        InstalledFonts.SelectedItem = new FontFamily("Microsoft YaHei");
        if (InstalledFonts.SelectedIndex < 0)
            InstalledFonts.SelectedIndex = 0;
        if (path is not null)
            LoadFile(path);
    }

    private void OpenFont_Click(object sender, RoutedEventArgs e)
    {
        var dialog = (OpenFileDialog)Resources["FontDialog"];
        if (dialog.ShowDialog(this) == true)
            LoadFile(dialog.FileName);
    }

    private void LoadFile(string path)
    {
        try
        {
            var font = LocalFont.Apply(path, PreviewText, out string name);
            if (font is null)
            {
                MessageBox.Show(this, "无法匹配所选字体。", Title);
                return;
            }

            InstalledFonts.SelectedIndex = -1;
            _font = font;
            Status.Text = $"{name} · {Path.GetFileName(path)}";
            UpdateMetrics();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or NotSupportedException or COMException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void InstalledFonts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (InstalledFonts.SelectedItem is not FontFamily family)
            return;

        PreviewText.FontFamily = family;
        PreviewText.FontWeight = FontWeights.Normal;
        PreviewText.FontStyle = FontStyles.Normal;
        PreviewText.FontStretch = FontStretches.Normal;
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _font = typeface.TryGetGlyphTypeface(out var font) ? font : null;
        Status.Text = _font is null ? "此字体没有单一字形文件，请选择其他字体。" : family.Source;
        UpdateMetrics();
    }

    private void SizeInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized)
            UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        if (!double.TryParse(SizeInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double size) ||
            !double.IsFinite(size) || size is < 1 or > 1000)
        {
            InvalidSize.Visibility = Visibility.Visible;
            Metrics.ItemsSource = null;
            return;
        }

        InvalidSize.Visibility = Visibility.Collapsed;
        PreviewText.FontSize = size;
        Metrics.ItemsSource = _font is { } font
            ? "十Xx".Select(c => GlyphMeasurement.Measure(font, c, size)).ToArray()
            : null;
    }
}
