using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphStudio;

public partial class GenerateWindow : Window
{
    private const int BatchSize = 20;
    private CancellationTokenSource? _generation;

    private sealed record Result(string Name, int M, int N, bool[,] Orientation)
    {
        internal MainWindow? Editor { get; set; }
    }

    /// <summary>设置三层图的外部端口数量。</summary>
    public GenerateWindow()
    {
        InitializeComponent();
        Closed += (_, _) => _generation?.Cancel();
    }

    private async void Generate(object sender, RoutedEventArgs e)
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

        using var cancellation = new CancellationTokenSource();
        _generation = cancellation;
        var token = cancellation.Token;
        GenerateButton.IsEnabled = Inputs.IsEnabled = Outputs.IsEnabled = false;
        StopButton.IsEnabled = true;
        Results.Items.Clear();
        SetStatus("Progress");
        try
        {
            using var graphs = EdgeOrientation.Enumerate(m, n, token).GetEnumerator();
            while (await Task.Run(graphs.MoveNext, token))
            {
                token.ThrowIfCancellationRequested();
                int count = Results.Items.Count;
                if (count > 0 && count % BatchSize == 0 && MessageBox.Show(this,
                    string.Format((string)Resources["Continue"], count, BatchSize), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    SetStatus("Stopped");
                    return;
                }
                var name = string.Format((string)Resources["GraphName"], m, n, count + 1);
                var result = new Result(name, m, n, graphs.Current);
                Results.Items.Add(result);
                SetStatus("Progress");
                Open(result);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            SetStatus("Finished");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStatus("Stopped");
        }
        finally
        {
            _generation = null;
            StopButton.IsEnabled = false;
            GenerateButton.IsEnabled = Inputs.IsEnabled = Outputs.IsEnabled = true;
        }
    }

    private void SetStatus(string key) => Status.Text = string.Format((string)Resources[key], Results.Items.Count);

    private void Stop(object sender, RoutedEventArgs e) => _generation?.Cancel();

    private void ExitProcess(object sender, RoutedEventArgs e) => Environment.Exit(0);

    private void OpenSelected(object sender, MouseButtonEventArgs e)
    {
        if (Results.SelectedItem is Result result) Open(result);
    }

    private void Open(Result result)
    {
        if (result.Editor is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var editor = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
        result.Editor = editor;
        editor.Closed += (_, _) => result.Editor = null;
        editor.Generate(result.M, result.N, (string)Resources["Input"], (string)Resources["Output"], result.Orientation);
        editor.Title = $"{result.Name} — {editor.Title}";
        var area = SystemParameters.WorkArea;
        double shift = Results.Items.IndexOf(result) % 8 * 24;
        editor.Left = area.Left + Math.Min(shift, Math.Max(0, area.Width - editor.Width));
        editor.Top = area.Top + Math.Min(shift, Math.Max(0, area.Height - editor.Height));
        editor.Show();
    }
}
