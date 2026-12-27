using System.Windows;
using System.Windows.Media;

namespace GraphStudio;

public partial class GenerateWindow : Window
{
    /// <summary>设置三层图的外部端口数量。</summary>
    public GenerateWindow() => InitializeComponent();

    private void Generate(object sender, RoutedEventArgs e)
    {
        CapacityError.Visibility = Visibility.Collapsed;
        if (!int.TryParse(Inputs.Text, out int m) || !int.TryParse(Outputs.Text, out int n) ||
            m < 1 || n < 1)
        {
            Hint.Foreground = Brushes.OrangeRed;
            return;
        }

        Hint.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty);
        long size = (long)m + n;
        if (size > Array.MaxLength / size)
        {
            CapacityError.Visibility = Visibility.Visible;
            return;
        }
        var editor = new MainWindow();
        editor.Generate(m, n, (string)Resources["Input"], (string)Resources["Output"]);
        editor.Show();
    }
}
