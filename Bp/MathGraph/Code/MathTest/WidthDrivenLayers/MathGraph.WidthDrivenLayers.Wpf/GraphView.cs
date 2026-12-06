using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.WidthDrivenLayers;

namespace MathGraph.WidthDrivenLayers.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private const double Side = 18;
    private const double Header = 70;
    private const double Bottom = 18;
    private const double NodeWidth = 96;
    private const double NodeHeight = 24;
    private const double ColumnPitch = 148;
    private const double RowPitch = 32;

    private static readonly Typeface LabelFont = new("Microsoft YaHei UI");
    private static readonly Brush Ink = ColorBrush(23, 43, 69);
    private static readonly Brush Muted = ColorBrush(65, 87, 118);
    private static readonly Brush PortBackground = ColorBrush(231, 244, 255);
    private static readonly Brush LayerBackground = ColorBrush(244, 247, 251);
    private static readonly Brush SelectedFill = ColorBrush(211, 231, 255);
    private static readonly Pen BorderPen = MakePen(ColorBrush(173, 191, 212), 1);
    private static readonly Pen WirePen = MakePen(ColorBrush(129, 151, 177), 1);
    private static readonly Pen ActivePen = MakePen(ColorBrush(21, 88, 163), 2);

    private LayerGraph? _graph;
    private (int Column, int Index)? _selection;
    private int _maxWidth;

    internal event EventHandler? SelectionChanged;

    internal void SetGraph(LayerGraph? graph)
    {
        _graph = graph;
        _selection = null;
        _maxWidth = graph is null ? 0 : Enumerable.Range(0, graph.ColumnCount).Max(graph.GetColumnWidth);
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal string DescribeSelection()
    {
        if (_graph is not { } graph || _selection is not { } selected)
            return "点击节点可高亮其接线。";

        var incoming = new List<string>();
        var outgoing = new List<string>();
        foreach (var edge in graph.Edges)
        {
            if (selected == (edge.SourceColumn + 1, edge.TargetIndex))
                incoming.Add(NodeName(graph, edge.SourceColumn, edge.SourceIndex));
            if (selected == (edge.SourceColumn, edge.SourceIndex))
                outgoing.Add(NodeName(graph, edge.SourceColumn + 1, edge.TargetIndex));
        }

        var degree = graph.GetDegree(selected.Column, selected.Index);
        return $"{NodeName(graph, selected.Column, selected.Index)}（入度 {degree.InDegree}，出度 {degree.OutDegree}）  ·  来自：{Join(incoming)}  ·  连至：{Join(outgoing)}";
    }

    protected override Size MeasureOverride(Size availableSize) => _graph is { } graph
        ? new Size(2 * Side + NodeWidth + (graph.ColumnCount - 1) * ColumnPitch,
            Header + Math.Max(1, _maxWidth) * RowPitch + Bottom)
        : new Size();

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_graph is not { } graph)
            return;

        var size = RenderSize;
        drawingContext.DrawRectangle(Brushes.White, null, new Rect(size));
        for (var column = 0; column < graph.ColumnCount; column++)
        {
            var x = ColumnX(graph, column);
            var port = column == 0 || column == graph.ColumnCount - 1;
            var band = new Rect(x - NodeWidth / 2 - 5, 10, NodeWidth + 10, size.Height - 20);
            drawingContext.DrawRoundedRectangle(port ? PortBackground : LayerBackground, null, band, 8, 8);
            var title = column == 0 ? "入口边界" : port ? "出口边界" : $"第 {column} 层";
            DrawLabel(drawingContext, title, x, 27, 14, Ink);
            DrawLabel(drawingContext, $"{(port ? "端口" : "实际宽度")} {graph.GetColumnWidth(column)}", x, 49, 12, Muted);
        }

        if (_maxWidth == 0)
        {
            DrawLabel(drawingContext, "空图：没有端口或连边", size.Width / 2, (Header + size.Height - Bottom) / 2, 14, Muted);
            return;
        }

        foreach (var edge in graph.Edges)
        {
            if (!IsSelected(edge))
                DrawWire(drawingContext, graph, edge, WirePen);
        }

        if (_selection.HasValue)
        {
            foreach (var edge in graph.Edges)
            {
                if (IsSelected(edge))
                    DrawWire(drawingContext, graph, edge, ActivePen);
            }
        }

        for (var column = 0; column < graph.ColumnCount; column++)
        {
            var width = graph.GetColumnWidth(column);
            for (var index = 0; index < width; index++)
            {
                var center = NodeCenter(graph, column, index, width);
                var selected = _selection == (column, index);
                drawingContext.DrawRoundedRectangle(selected ? SelectedFill : Brushes.White,
                    selected ? ActivePen : BorderPen, NodeRect(center), 5, 5);
                var degree = graph.GetDegree(column, index);
                DrawLabel(drawingContext, $"{NodeId(graph, column, index)} · {degree.InDegree}/{degree.OutDegree}",
                    center.X, center.Y, 12, Ink);
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_graph is not { } graph)
            return;

        var position = e.GetPosition(this);
        _selection = null;
        for (var column = 0; column < graph.ColumnCount; column++)
        {
            if (Math.Abs(position.X - ColumnX(graph, column)) > NodeWidth / 2)
                continue;

            var width = graph.GetColumnWidth(column);
            for (var index = 0; index < width; index++)
            {
                if (NodeRect(NodeCenter(graph, column, index, width)).Contains(position))
                {
                    _selection = (column, index);
                    break;
                }
            }

            break;
        }

        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private bool IsSelected(LayerEdge edge) => _selection == (edge.SourceColumn, edge.SourceIndex) ||
        _selection == (edge.SourceColumn + 1, edge.TargetIndex);

    private double ColumnX(LayerGraph graph, int column) => Side + NodeWidth / 2 +
        column * (RenderSize.Width - 2 * Side - NodeWidth) / (graph.ColumnCount - 1);

    private Point NodeCenter(LayerGraph graph, int column, int index, int width)
    {
        var bodyHeight = RenderSize.Height - Header - Bottom;
        var spacing = bodyHeight / _maxWidth;
        return new Point(ColumnX(graph, column), Header + bodyHeight / 2 + (index - (width - 1) / 2.0) * spacing);
    }

    private void DrawWire(DrawingContext context, LayerGraph graph, LayerEdge edge, Pen pen)
    {
        var nextColumn = edge.SourceColumn + 1;
        var source = NodeCenter(graph, edge.SourceColumn, edge.SourceIndex, graph.GetColumnWidth(edge.SourceColumn));
        var target = NodeCenter(graph, nextColumn, edge.TargetIndex, graph.GetColumnWidth(nextColumn));
        var startX = source.X + NodeWidth / 2;
        var endX = target.X - NodeWidth / 2;
        var tip = new Point(endX, target.Y);
        var arrowX = endX - Math.Min(9, (endX - startX) / 3);
        context.DrawLine(pen, new Point(startX, source.Y), new Point(arrowX, target.Y));
        context.DrawLine(pen, new Point(arrowX, target.Y), tip);
        context.DrawLine(pen, new Point(endX - 5, target.Y - 3), tip);
        context.DrawLine(pen, new Point(endX - 5, target.Y + 3), tip);
    }

    private void DrawLabel(DrawingContext context, string text, double x, double y, double size, Brush brush)
    {
        var label = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight, LabelFont,
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        context.DrawText(label, new Point(x - label.Width / 2, y - label.Height / 2));
    }

    private static Rect NodeRect(Point center) => new(center.X - NodeWidth / 2, center.Y - NodeHeight / 2, NodeWidth, NodeHeight);

    private static string NodeId(LayerGraph graph, int column, int index) => column == 0 ? $"P{index + 1}" :
        column == graph.ColumnCount - 1 ? $"Q{index + 1}" : $"{index + 1}";

    private static string NodeName(LayerGraph graph, int column, int index) => column == 0 || column == graph.ColumnCount - 1
        ? NodeId(graph, column, index) : $"第 {column} 层 #{index + 1}";

    private static string Join(List<string> nodes) => nodes.Count == 0 ? "无" : string.Join("、", nodes);

    private static SolidColorBrush ColorBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
