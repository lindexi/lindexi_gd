using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.OddNodeFractal.Wpf.Model;

namespace MathGraph.OddNodeFractal.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private static readonly Brush Ink = Paint(23, 45, 71);
    private static readonly Brush EdgeInk = Paint(57, 82, 110);
    private static readonly Brush Muted = Paint(72, 96, 121);
    private static readonly Brush Forward = Paint(34, 104, 182);
    private static readonly Brush Reverse = Paint(145, 84, 19);
    private static readonly Brush ForwardFill = Paint(40, 116, 206, 12);
    private static readonly Brush ReverseFill = Paint(222, 149, 57, 17);
    private static readonly Brush HoverFill = Paint(230, 241, 255);
    private static readonly Brush BoundaryFill = Paint(225, 237, 250);
    private static readonly Typeface Typeface = new("Microsoft YaHei UI, Segoe UI");

    private GraphLayout layout;
    private double scale = 1;
    private Vector offset;
    private bool autoFit = true;
    private Point down;
    private Vector downOffset;
    private MouseButton? dragButton;
    private bool dragging;
    private GraphLayout.Item? hovered;

    internal event Action<string>? ExpandRequested;
    internal event Action<string>? CollapseRequested;

    internal GraphView(OddGraph graph)
    {
        layout = new GraphLayout(graph);
        ClipToBounds = true;
        SizeChanged += (_, e) =>
        {
            if (autoFit)
                Fit();
            else
            {
                offset += new Vector((e.NewSize.Width - e.PreviousSize.Width) / 2,
                    (e.NewSize.Height - e.PreviousSize.Height) / 2);
                InvalidateVisual();
            }
        };
    }

    internal void SetGraph(OddGraph graph, string? changedPath = null)
    {
        var next = new GraphLayout(graph);
        if (!autoFit && changedPath is not null)
            offset += (Center(layout.GetBounds(changedPath)) - Center(next.GetBounds(changedPath))) * scale;
        layout = next;
        SetHovered(null);
        if (changedPath is null || autoFit)
            Fit();
        else
            InvalidateVisual();
    }

    internal void Fit()
    {
        autoFit = true;
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;
        scale = FitScale();
        offset = new Vector((ActualWidth - layout.Bounds.Width * scale) / 2,
            (ActualHeight - layout.Bounds.Height * scale) / 2);
        InvalidateVisual();
    }

    internal void Zoom(double factor) => Zoom(factor, new Point(ActualWidth / 2, ActualHeight / 2));

    private double FitScale() => Math.Min(1.25,
        Math.Min(Math.Max(1, ActualWidth - 48) / layout.Bounds.Width,
            Math.Max(1, ActualHeight - 48) / layout.Bounds.Height));

    private void Zoom(double factor, Point anchor)
    {
        double next = Math.Clamp(scale * factor, Math.Min(scale, FitScale() / 4), 4);
        if (next == scale)
            return;
        Point worldAnchor = ToWorld(anchor);
        scale = next;
        offset = anchor - new Point(worldAnchor.X * scale, worldAnchor.Y * scale);
        autoFit = false;
        SetHovered(null);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var viewport = new Rect(RenderSize);
        context.DrawRectangle(Brushes.White, null, viewport);
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return;

        foreach (var group in layout.Groups)
        {
            var rect = ToScreen(group.Bounds);
            if (!rect.IntersectsWith(viewport))
                continue;
            var stroke = group.IsReversed ? Reverse : Forward;
            var fill = group.IsReversed ? ReverseFill : ForwardFill;
            context.DrawRoundedRectangle(fill, new Pen(stroke, group == hovered ? 2 : 1), rect, 8, 8);
            if (rect.Width >= 40 && scale >= 0.28)
            {
                string label = rect.Width >= 115
                    ? Format(group.IsReversed ? "ReverseGroup" : "ForwardGroup", group.Label)
                    : group.Label;
                DrawText(context, label, stroke, 11, new Rect(rect.X + 6, rect.Y + 2, rect.Width - 12, 15), false);
            }
        }

        var worldViewport = new Rect(ToWorld(viewport.TopLeft), ToWorld(viewport.BottomRight));
        var edgePen = new Pen(EdgeInk, Math.Clamp(scale * 1.15, 0.65, 1.8) / scale);
        var arrows = new StreamGeometry();
        using (var arrowContext = arrows.Open())
        {
            context.PushTransform(new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y));
            foreach (var connection in layout.Connections)
            {
                if (!connection.Line.Bounds.IntersectsWith(worldViewport))
                    continue;
                context.DrawGeometry(null, edgePen, connection.Line);
                var tip = ToScreen(connection.Tip);
                double length = Math.Clamp(scale * 10, 2, 10);
                arrowContext.BeginFigure(tip, true, true);
                arrowContext.LineTo(tip + new Vector(-length, -length * 0.43), false, false);
                arrowContext.LineTo(tip + new Vector(-length, length * 0.43), false, false);
            }
            context.Pop();
        }
        context.DrawGeometry(EdgeInk, null, arrows);

        foreach (var node in layout.Nodes)
        {
            var rect = ToScreen(node.Bounds);
            if (!rect.IntersectsWith(viewport))
                continue;
            Brush fill = node.IsBoundary ? BoundaryFill : node == hovered ? HoverFill : Brushes.White;
            Brush stroke = node.IsBoundary ? Muted : node == hovered ? Forward : Ink;
            double radius = Math.Min(rect.Height / 2, 8);
            context.DrawRoundedRectangle(fill, new Pen(stroke, node == hovered ? 2 : Math.Clamp(scale, 0.55, 1.5)), rect, radius, radius);
            if (rect.Width >= 23 && rect.Height >= 13)
                DrawText(context, node.Label, Ink, Math.Clamp(scale * 13, 9, 18), rect, true);
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (dragButton is not null || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle) || !CaptureMouse())
            return;
        down = e.GetPosition(this);
        downOffset = offset;
        dragButton = e.ChangedButton;
        dragging = false;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = e.GetPosition(this);
        if (dragButton is null)
        {
            SetHovered(HitNode(point) ?? HitGroup(point));
            return;
        }
        var delta = point - down;
        if (!dragging && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        dragging = true;
        autoFit = false;
        offset = downOffset + delta;
        SetHovered(null);
        Cursor = Cursors.SizeAll;
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        var point = e.GetPosition(this);
        if (e.ChangedButton == dragButton)
        {
            var node = !dragging && e.ChangedButton == MouseButton.Left && IsMouseOver &&
                Math.Abs(point.X - down.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - down.Y) < SystemParameters.MinimumVerticalDragDistance ? HitNode(point) : null;
            ReleaseMouseCapture();
            SetHovered(node ?? HitNode(point) ?? HitGroup(point));
            if (node is not null)
                ExpandRequested?.Invoke(node.Path);
            e.Handled = true;
        }
        else if (dragButton is null && e.ChangedButton == MouseButton.Right && HitGroup(point) is { } group)
        {
            CollapseRequested?.Invoke(group.Path);
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragButton = null;
        dragging = false;
        Cursor = hovered is { IsGroup: false } ? Cursors.Hand : Cursors.Arrow;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (dragButton is null)
            SetHovered(null);
    }

    private GraphLayout.Item? HitNode(Point point)
    {
        var world = ToWorld(point);
        foreach (var node in layout.Nodes)
        {
            if (!node.IsBoundary && node.Bounds.Contains(world))
                return node;
        }
        return null;
    }

    private GraphLayout.Item? HitGroup(Point point)
    {
        var world = ToWorld(point);
        for (int i = layout.Groups.Count - 1; i >= 0; i--)
        {
            if (layout.Groups[i].Bounds.Contains(world))
                return layout.Groups[i];
        }
        return null;
    }

    private void SetHovered(GraphLayout.Item? item)
    {
        if (hovered == item)
            return;
        hovered = item;
        Cursor = item is { IsGroup: false } ? Cursors.Hand : Cursors.Arrow;
        ToolTip = item switch
        {
            { IsGroup: true } => Format("GroupHint", item.Path),
            not null => Format("LeafHint", item.Path, item.Degree.Incoming, item.Degree.Outgoing),
            _ => null
        };
        InvalidateVisual();
    }

    private Point ToWorld(Point point) => new((point.X - offset.X) / scale, (point.Y - offset.Y) / scale);
    private Point ToScreen(Point point) => new(point.X * scale + offset.X, point.Y * scale + offset.Y);
    private Rect ToScreen(Rect rect) => new(ToScreen(rect.TopLeft), ToScreen(rect.BottomRight));
    private static Point Center(Rect rect) => rect.TopLeft + new Vector(rect.Width / 2, rect.Height / 2);

    private void DrawText(DrawingContext context, string text, Brush brush, double fontSize, Rect box, bool centered)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Typeface, fontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = box.Width,
            MaxLineCount = 1,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left,
            Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(formatted, new Point(box.X, box.Y + (box.Height - formatted.Height) / 2));
    }

    private string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);

    private static Brush Paint(byte red, byte green, byte blue, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }
}
