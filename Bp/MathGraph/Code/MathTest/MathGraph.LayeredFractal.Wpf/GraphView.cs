using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.LayeredFractal.Wpf.Model;

namespace MathGraph.LayeredFractal.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private const double MaxZoom = 5;
    private const double FitMargin = 18;
    private static readonly Typeface Typeface = new("Microsoft YaHei UI");
    private static readonly Brush Ink = ColorBrush(24, 50, 74);
    private static readonly Brush Muted = ColorBrush(66, 91, 116);
    private static readonly Brush EdgeBrush = ColorBrush(74, 101, 131);
    private static readonly Brush LayerFill = ColorBrush(231, 240, 249);
    private static readonly Brush AltLayerFill = ColorBrush(239, 245, 251);
    private static readonly Brush GroupFill = ColorBrush(249, 252, 255);
    private static readonly Brush ReverseFill = ColorBrush(251, 248, 255);
    private static readonly Brush BoundaryFill = ColorBrush(231, 237, 243);
    private static readonly Brush ForkFill = ColorBrush(255, 240, 216);
    private static readonly Brush MergeFill = ColorBrush(237, 229, 255);
    private static readonly Pen EdgePen = Line(EdgeBrush, 1.5);
    private static readonly Pen GroupPen = Line(ColorBrush(93, 126, 163), 1.25);
    private static readonly Pen ReversePen = Line(ColorBrush(122, 88, 171), 1.25);
    private static readonly Pen NodePen = Line(ColorBrush(86, 126, 169), 1.4);
    private static readonly Pen ForkPen = Line(ColorBrush(150, 81, 12), 1.8);
    private static readonly Pen MergePen = Line(ColorBrush(99, 67, 158), 1.8);

    private GraphLayout? layout;
    private Vector offset;
    private bool fitting = true;
    private MouseButton? dragButton;
    private Point lastPointer;

    internal GraphView()
    {
        ClipToBounds = true;
    }

    internal event Action<string>? ExpandRequested;
    internal event Action<string>? CollapseRequested;
    internal event Action? ViewChanged;
    internal double Scale { get; private set; } = 1;

    internal void ShowGraph(LayeredGraph graph, string? anchor = null)
    {
        var previous = anchor is null ? null : layout?.Find(anchor);
        layout = new GraphLayout(graph);
        if (fitting || anchor is null)
        {
            Fit();
            return;
        }

        if (previous is not null && layout.Find(anchor) is { } current)
            offset += (Center(previous.Bounds) - Center(current.Bounds)) * Scale;
        Refresh();
    }

    internal void Fit()
    {
        fitting = true;
        if (layout is null || ActualWidth <= 2 * FitMargin || ActualHeight <= 2 * FitMargin)
            return;

        var bounds = layout.Bounds;
        Scale = Math.Min(1.4, Math.Min((ActualWidth - 2 * FitMargin) / bounds.Width,
            (ActualHeight - 2 * FitMargin) / bounds.Height));
        offset = new Vector(ActualWidth / 2, ActualHeight / 2) - (Vector)Center(bounds) * Scale;
        Refresh();
    }

    internal void Zoom(double factor) => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (fitting)
            Fit();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (layout is null)
            return;

        context.PushTransform(new MatrixTransform(Scale, 0, 0, Scale, offset.X, offset.Y));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var visible = new Rect(ToGraph(new Point()), ToGraph(new Point(ActualWidth, ActualHeight)));
        var layers = layout.Layers.ToLookup(layer => layer.Depth);
        foreach (var level in layout.Groups.GroupBy(group => group.Depth).OrderBy(level => level.Key))
        {
            foreach (var group in level)
            {
                if (!group.Bounds.IntersectsWith(visible))
                    continue;

                var reverse = group.Orientation == Direction.Reverse;
                var (fill, pen) = group.Depth == 0
                    ? (GroupFill, GroupPen)
                    : Appearance(group, reverse ? ReverseFill : GroupFill, reverse ? ReversePen : GroupPen);
                context.DrawRoundedRectangle(fill, pen, group.Bounds, 9, 9);
                string title = group.Depth == 0 ? Text("RootLabel")
                    : $"{group.Path[5..]}  ·  {OrientationText(group.Orientation)}  ·  {PortText(group.Degree)}";
                var label = Label(title, 15, Ink, dpi);
                context.DrawText(label, new Point(group.Bounds.Left + 16, group.Bounds.Top + 9));
            }

            foreach (var layer in layers[level.Key])
            {
                if (!layer.Bounds.IntersectsWith(visible))
                    continue;

                context.DrawRoundedRectangle(layer.Index % 2 == 0 ? LayerFill : AltLayerFill, null, layer.Bounds, 6, 6);
                string text = string.Format(CultureInfo.CurrentCulture, Text("LayerFormat"), layer.Index, layer.Width);
                DrawCentered(context, Label(text, 13, Muted, dpi), layer.Bounds, layer.Bounds.Top + 7);
            }
        }

        foreach (var edge in layout.Connections)
            DrawEdge(context, edge);
        foreach (var node in layout.Nodes)
        {
            if (!node.Bounds.IntersectsWith(visible))
                continue;

            var (fill, pen) = Appearance(node, node.IsBoundary ? BoundaryFill : Brushes.White, NodePen);
            context.DrawRoundedRectangle(fill, pen, node.Bounds, 7, 7);
            string name = node.IsBoundary ? node.Name : node.Name switch
            {
                "X" or "Z" => $"{node.Name} · {Text(node.Degree.Outgoing == 2 ? "ForkLabel" : "MergeLabel")}",
                _ => node.Name,
            };
            DrawCentered(context, Label(name, 16, Ink, dpi), node.Bounds, node.Bounds.Top + (node.IsBoundary ? 13 : 3));
            if (!node.IsBoundary)
                DrawCentered(context, Label(PortText(node.Degree), 12, Muted, dpi), node.Bounds, node.Bounds.Top + 26);

            for (int index = 0; index < node.Degree.Outgoing; index++)
                context.DrawEllipse(EdgeBrush, null, GraphLayout.GetPort(node, index, outgoing: true), 2.7, 2.7);
        }

        // Arrowheads end on the input ports and are drawn above the receiving nodes.
        foreach (var edge in layout.Connections)
        {
            var end = edge.End;
            var arrow = new StreamGeometry();
            using (var points = arrow.Open())
            {
                points.BeginFigure(end, true, true);
                points.LineTo(new Point(end.X - 9, end.Y - 4), true, false);
                points.LineTo(new Point(end.X - 9, end.Y + 4), true, false);
            }
            context.DrawGeometry(EdgeBrush, null, arrow);
        }

        context.Pop();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (dragButton.HasValue)
            return;

        var pointer = e.GetPosition(this);
        var item = Hit(ToGraph(pointer));
        if (e.ChangedButton == MouseButton.Left && item is { IsBoundary: false, Orientation: null })
        {
            ExpandRequested?.Invoke(item.Path);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            var group = item?.Orientation is not null ? item : item?.Parent;
            if (group is { Parent: not null })
            {
                CollapseRequested?.Invoke(group.Path);
                e.Handled = true;
            }
        }
        else if ((e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && item is null)) && CaptureMouse())
        {
            dragButton = e.ChangedButton;
            lastPointer = pointer;
            Cursor = Cursors.SizeAll;
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pointer = e.GetPosition(this);
        if (dragButton.HasValue)
        {
            var delta = pointer - lastPointer;
            lastPointer = pointer;
            if (delta.LengthSquared > 0)
            {
                fitting = false;
                offset += delta;
                InvalidateVisual();
            }
        }
        else
        {
            Cursor = Hit(ToGraph(pointer)) is { CanExpand: true, Orientation: null } ? Cursors.Hand : Cursors.Arrow;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == dragButton)
        {
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragButton = null;
        Cursor = Cursors.Arrow;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAt(e.GetPosition(this), Math.Pow(1.2, e.Delta / 120.0));
        e.Handled = true;
    }

    internal static string OrientationText(Direction? direction) => Text(direction == Direction.Reverse ? "ReverseLabel" : "ForwardLabel");

    internal static string Text(string key) => (string)Application.Current.FindResource(key);

    private static string PortText(Degree degree) =>
        string.Format(CultureInfo.CurrentCulture, Text("NodeFormat"), degree.Incoming, degree.Outgoing);

    private static (Brush Fill, Pen Pen) Appearance(GraphLayout.Item item, Brush fill, Pen pen) => item.Name switch
    {
        "X" or "Z" when item.Degree.Outgoing == 2 => (ForkFill, ForkPen),
        "X" or "Z" => (MergeFill, MergePen),
        _ => (fill, pen),
    };

    private static void DrawEdge(DrawingContext context, GraphLayout.Connection edge)
    {
        double middle = (edge.Exit + edge.Entry) / 2;
        var curve = new StreamGeometry();
        using (var points = curve.Open())
        {
            points.BeginFigure(edge.Start, false, false);
            points.LineTo(new Point(edge.Exit, edge.Start.Y), true, false);
            points.BezierTo(new Point(middle, edge.Start.Y), new Point(middle, edge.End.Y),
                new Point(edge.Entry, edge.End.Y), true, false);
            points.LineTo(edge.End, true, false);
        }
        context.DrawGeometry(null, EdgePen, curve);
    }

    private GraphLayout.Item? Hit(Point point)
    {
        if (layout is null)
            return null;
        foreach (var node in layout.Nodes)
            if (node.Bounds.Contains(point))
                return node;
        for (int i = layout.Groups.Count - 1; i > 0; i--)
            if (layout.Groups[i].Bounds.Contains(point))
                return layout.Groups[i];
        return null;
    }

    private void ZoomAt(Point pointer, double factor)
    {
        var anchor = ToGraph(pointer);
        fitting = false;
        Scale = Math.Clamp(Scale * factor, Math.Min(Scale, 0.04), MaxZoom);
        offset = (Vector)pointer - (Vector)anchor * Scale;
        Refresh();
    }

    private Point ToGraph(Point point) => (Point)(((Vector)point - offset) / Scale);

    private void Refresh()
    {
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private static Point Center(Rect bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    private static FormattedText Label(string text, double size, Brush foreground, double dpi) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface, size, foreground, dpi);

    private static void DrawCentered(DrawingContext context, FormattedText text, Rect bounds, double top) =>
        context.DrawText(text, new Point(bounds.Left + (bounds.Width - text.Width) / 2, top));

    private static Brush ColorBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen Line(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }
}
