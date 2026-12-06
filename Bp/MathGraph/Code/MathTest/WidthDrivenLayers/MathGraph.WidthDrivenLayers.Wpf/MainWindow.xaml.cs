using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MathGraph.WidthDrivenLayers;

namespace MathGraph.WidthDrivenLayers.Wpf;

public partial class MainWindow : Window
{
    private static readonly GraphBudget RenderBudget = new(MaxLayers: 24, MaxVertices: 600, MaxEdges: 750);
    private readonly List<(TextBox Input, TextBlock Range)> _editors = [];
    private WidthOptions? _options;
    private bool _building;
    private bool _hasStarted;

    public MainWindow()
    {
        InitializeComponent();
        BudgetText.Text = $"绘制预算：最多 {RenderBudget.MaxLayers} 层、{RenderBudget.MaxVertices} 个顶点（含端口）、{RenderBudget.MaxEdges} 条边。层宽留空为自动。";
        InputBox.TextChanged += ParametersChanged;
        OutputBox.TextChanged += ParametersChanged;
        LayerBox.TextChanged += ParametersChanged;
        Chart.SelectionChanged += (sender, args) =>
        {
            SelectionText.Text = Chart.DescribeSelection();
            SelectionText.Visibility = Visibility.Visible;
        };
        RefreshOptions();
    }

    private void ParametersChanged(object sender, TextChangedEventArgs e)
    {
        Chart.SetGraph(null);
        ChartScroll.Visibility = Visibility.Collapsed;
        SelectionText.Visibility = Visibility.Collapsed;
        Placeholder.Text = _hasStarted ? "参数已修改，旧图已失效。请重新点击开始。" : "点击开始生成接线图。";
        Placeholder.Visibility = Visibility.Visible;
        RefreshOptions();
    }

    private void RefreshOptions()
    {
        _options = null;
        StartButton.IsEnabled = false;
        if (!TryCount(InputBox.Text, out var inputs) || !TryCount(OutputBox.Text, out var outputs))
        {
            LayerRangeText.Text = "真实层 L：等待有效的入口数和出口数。";
            WidthEditors.Visibility = Visibility.Collapsed;
            StatusText.Text = "P 和 Q 必须是非负整数。";
            return;
        }

        var range = WidthDrivenGraph.GetLayerCountRange(inputs, outputs, RenderBudget);
        LayerRangeText.Text = $"真实层 L（未计固定宽度）：数学 {FormatRange(range.Mathematical)}  ·  性能 {FormatRange(range.WithinBudget)}";
        var hasLayerCount = TryCount(LayerBox.Text, out var layers);
        if (!hasLayerCount || !WidthOptions.Contains(range.WithinBudget, layers))
        {
            WidthEditors.Visibility = Visibility.Collapsed;
            StatusText.Text = !hasLayerCount ? "L 必须是非负整数。" :
                !WidthOptions.Contains(range.Mathematical, layers) ? "L 不在数学可行范围内。" : "L 超出绘制预算。";
            return;
        }

        SetEditorCount(layers);
        WidthEditors.Visibility = layers > 0 ? Visibility.Visible : Visibility.Collapsed;
        var fixedWidths = new int?[layers];
        for (var index = 0; index < layers; index++)
        {
            var text = _editors[index].Input.Text;
            if (!string.IsNullOrWhiteSpace(text))
                fixedWidths[index] = TryCount(text, out var width) ? width : 0;
        }

        var options = new WidthOptions(inputs, outputs, fixedWidths, RenderBudget);
        for (var index = 0; index < layers; index++)
        {
            var editor = _editors[index];
            var widthRange = options.GetRange(index);
            var performance = options.OtherValuesAreValid(index) ? FormatRange(widthRange.WithinBudget) : "待修正其他层";
            editor.Range.Text = $"数学 {FormatRange(widthRange.Mathematical)}\n性能 {performance}";
            AutomationProperties.SetHelpText(editor.Input, editor.Range.Text);
            editor.Input.BorderBrush = fixedWidths[index] is int width && !WidthOptions.Contains(widthRange.WithinBudget, width)
                ? Brushes.IndianRed : null;
            if (editor.Input.BorderBrush is null)
                editor.Input.ClearValue(Control.BorderBrushProperty);
        }

        if (!options.OtherValuesAreValid(-1))
            StatusText.Text = "请修正不在数学范围内的固定宽度。";
        else if (!options.FitsMinimum)
            StatusText.Text = "固定宽度组合超出绘制预算，请减小宽度或留空。";
        else
        {
            _options = options;
            StartButton.IsEnabled = !_building;
            StatusText.Text = layers > 0 ? "宽度性能范围已计入其他固定层；其他留空层按最小宽度估算。" : "零层时，同编号端口直接接线。";
        }
    }

    private void SetEditorCount(int count)
    {
        while (_editors.Count > count)
        {
            _editors.RemoveAt(_editors.Count - 1);
            WidthEditors.Children.RemoveAt(WidthEditors.Children.Count - 1);
        }

        while (_editors.Count < count)
        {
            var input = new TextBox { Width = 62 };
            var label = new Label { Content = $"第 {_editors.Count + 1} 层", Target = input, Padding = new Thickness(0, 3, 7, 3) };
            var range = new TextBlock { Foreground = Brushes.SlateGray, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(label);
            row.Children.Add(input);
            var editor = new StackPanel { Width = 154, Margin = new Thickness(0, 3, 5, 5) };
            editor.Children.Add(row);
            editor.Children.Add(range);
            WidthEditors.Children.Add(editor);
            _editors.Add((input, range));
            input.TextChanged += ParametersChanged;
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e) => await GenerateAsync();

    private async Task GenerateAsync()
    {
        if (_options is not { } options || _building)
            return;

        _hasStarted = true;
        _building = true;
        StartButton.IsEnabled = false;
        StatusText.Text = "正在生成接线图…";
        try
        {
            var graph = await Task.Run(options.Build);
            if (!ReferenceEquals(options, _options))
                return;

            Chart.SetGraph(graph);
            ChartScroll.Visibility = Visibility.Visible;
            ChartScroll.ScrollToHome();
            Placeholder.Visibility = Visibility.Collapsed;
            SelectionText.Visibility = Visibility.Collapsed;
            var vertices = Enumerable.Range(0, graph.ColumnCount).Sum(graph.GetColumnWidth);
            var widths = graph.LayerWidths.Count > 0 ? string.Join("、", graph.LayerWidths) : "无（零层）";
            StatusText.Text = $"实际层宽：{widths}  ·  {vertices} 个顶点 / {graph.Edges.Count} 条边。节点标注：编号 · 入度/出度；点击可查看接线。";
        }
        catch (InvalidOperationException ex)
        {
            if (ReferenceEquals(options, _options))
                StatusText.Text = ex.Message;
        }
        finally
        {
            _building = false;
            StartButton.IsEnabled = _options is not null;
        }
    }

    private static bool TryCount(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static string FormatRange(CountRange? range) => range switch
    {
        null => "无可行值",
        { Maximum: null } bounds => $"≥{bounds.Minimum}（无上界）",
        { Maximum: int maximum } bounds when maximum == bounds.Minimum => maximum.ToString(CultureInfo.CurrentCulture),
        { } bounds => $"{bounds.Minimum}–{bounds.Maximum}"
    };
}
