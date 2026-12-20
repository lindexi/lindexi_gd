using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.ReversiblePortFractal.Lib;

namespace MathGraph.ReversiblePortFractal.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private static readonly Brush SparseEdgeBrush = CreateBrush(145, 76, 94, 115);
    private static readonly Brush DenseEdgeBrush = CreateBrush(76, 76, 94, 115);
    private static readonly Brush MutedEdgeBrush = CreateBrush(35, 76, 94, 115);
    private static readonly Brush IncomingBrush = Brushes.DarkViolet;
    private static readonly Brush OutgoingBrush = Brushes.DarkGreen;
    private static readonly Pen ForwardPen = CreatePen(Brushes.SteelBlue, 1.4);
    private static readonly Pen ReversePen = CreatePen(Brushes.DarkGoldenrod, 1.4);
    private static readonly Pen ExternalPen = CreatePen(Brushes.SlateGray, 1.4);
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private GraphLayout layout;
    private double? customScale;
    private Vector pan;
    private Point? press;
    private Point lastDrag;
    private string? pressedLeaf;
    private string? hoveredVertex;
    private bool dragged;

    internal ReversibleGraph Model { get; private set; } = new();
    internal event Action? Edited;
    internal event Action? BudgetExceeded;
    internal event Action<string?>? Hovered;

    public GraphView()
    {
        ClipToBounds = true;
        layout = new(Model);
        SizeChanged += (_, _) => InvalidateVisual();
    }

    internal void Reset(ReversibleGraph graph)
    {
        Model = graph;
        hoveredVertex = null;
        layout = new(graph);
        Fit();
        Edited?.Invoke();
    }

    internal void Fit()
    {
        customScale = null;
        pan = default;
        if (IsMouseOver) UpdateHover(Mouse.GetPosition(this));
        else SetHover(null, null);
        InvalidateVisual();
    }

    private double FitScale => Math.Max(0.000001, Math.Min((ActualWidth - 24) / layout.Extent.Width, (ActualHeight - 24) / layout.Extent.Height));
    private double Scale => customScale ?? FitScale;
    private Point WorldCenter => new(layout.Extent.Width / 2, layout.Extent.Height / 2);
    private Point ViewCenter => new(ActualWidth / 2, ActualHeight / 2);
    private Point Screen(Point point, double scale) => ViewCenter + pan + (point - WorldCenter) * scale;
    private Rect Screen(Rect rect, double scale) => new(Screen(rect.TopLeft, scale), Screen(rect.BottomRight, scale));

    protected override void OnRender(DrawingContext dc)
    {
        var view = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.White, null, view);
        double scale = Scale;
        double radius = ChannelLayout.NodeRadius * scale;
        foreach (var (module, box) in layout.Containers)
        {
            var rect = Screen(box, scale);
            if (!view.IntersectsWith(rect)) continue;
            var pen = module.Direction == Direction.Forward ? ForwardPen : ReversePen;
            dc.DrawRoundedRectangle(null, pen, rect, 6, 6);
            double titleSize = Math.Min(11, 13 * scale);
            if (titleSize >= 6) DrawLabel(dc, SlotName(module.Path),
                rect.TopLeft + new Vector(7, 4) * Math.Min(scale, 1), pen.Brush, false, titleSize);
        }

        DrawEdges(dc, view, scale);

        view.Inflate(radius, radius);
        foreach (var vertex in Model.Vertices.Values)
        {
            var center = Screen(layout.Nodes[vertex.Path], scale);
            if (!view.Contains(center)) continue;
            var pen = vertex.IsExternal ? ExternalPen : vertex.Degree.Incoming == 1 ? ReversePen : ForwardPen;
            dc.DrawEllipse(vertex.Path == hoveredVertex ? Brushes.LightYellow : Brushes.White, pen, center, radius, radius);
            double labelSize = Math.Min(11, 11 * scale);
            if (labelSize >= 6) DrawLabel(dc, SlotName(vertex.Path), center, Brushes.MidnightBlue, true, labelSize, radius * 1.7);
        }
    }

    private void DrawEdges(DrawingContext dc, Rect view, double scale)
    {
        var origin = Screen(new Point(), scale);
        view.Inflate(8, 8);
        var visible = new Rect((view.X - origin.X) / scale, (view.Y - origin.Y) / scale,
            view.Width / scale, view.Height / scale);
        var sparse = CreatePen(SparseEdgeBrush, Math.Min(1.05 / scale, 1.35));
        var dense = CreatePen(DenseEdgeBrush, Math.Min(0.8 / scale, 1.15));
        var muted = CreatePen(MutedEdgeBrush, dense.Thickness);
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, origin.X, origin.Y));
        foreach (var stroke in layout.Strokes)
        {
            if (!visible.IntersectsWith(stroke.Bounds)) continue;
            if (hoveredVertex is null)
                DrawStroke(stroke, stroke.Fan > 2 ? dense : sparse, false);
            else if (stroke.Edge.Source.Vertex != hoveredVertex && stroke.Edge.Target.Vertex != hoveredVertex)
                dc.DrawGeometry(null, muted, stroke.Geometry);
        }

        if (hoveredVertex is { } vertex)
        {
            double thickness = Math.Min(2 / scale, 3.8);
            var incoming = CreatePen(IncomingBrush, thickness);
            var outgoing = CreatePen(OutgoingBrush, thickness);
            foreach (var stroke in layout.Incident[vertex])
                if (visible.IntersectsWith(stroke.Bounds))
                    DrawStroke(stroke, stroke.Edge.Source.Vertex == vertex ? outgoing : incoming, true);
        }
        dc.Pop();

        void DrawStroke(GraphLayout.Stroke stroke, Pen pen, bool highlighted)
        {
            dc.DrawGeometry(null, pen, stroke.Geometry);
            double arrow = Math.Min(stroke.SlopeLength / 5, highlighted ? Math.Min(9 / scale, 16) :
                Math.Min(6 / scale, 10 / Math.Pow(Math.Max(1, stroke.Fan), 0.25)));
            if (arrow * scale < (highlighted ? 1 : 2)) return;
            var tail = stroke.ArrowTip - stroke.Direction * arrow;
            var side = new Vector(-stroke.Direction.Y, stroke.Direction.X) * (arrow * 0.38);
            dc.DrawLine(pen, tail + side, stroke.ArrowTip);
            dc.DrawLine(pen, tail - side, stroke.ArrowTip);
        }
    }

    private static Brush CreateBrush(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private void DrawLabel(DrawingContext dc, string label, Point origin, Brush brush, bool centered,
        double size, double maxWidth = double.PositiveInfinity)
    {
        var text = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelTypeface,
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.Width > maxWidth) return;
        dc.DrawText(text, centered ? origin - new Vector(text.Width / 2, text.Height / 2) : origin);
    }

    private static string SlotName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private string? HitLeaf(Point point, bool includeExternal = false)
    {
        double scale = Scale;
        double distance = Math.Max(6, ChannelLayout.NodeRadius * scale + 2);
        string? closest = null;
        foreach (var (path, center) in layout.Nodes)
        {
            if (!includeExternal && Model.Vertices[path].IsExternal) continue;
            double candidate = (Screen(center, scale) - point).Length;
            if (candidate > distance) continue;
            distance = candidate;
            closest = path;
        }
        return closest;
    }

    private string? HitContainer(Point point)
    {
        double scale = Scale;
        for (int i = layout.Containers.Length - 1; i >= 0; i--)
        {
            var (module, box) = layout.Containers[i];
            if (Screen(box, scale).Contains(point)) return module.Path;
        }
        return null;
    }

    private void RefreshAt(string path, Point oldPosition, bool expanded)
    {
        double scale = Scale;
        layout = new(Model);
        var newPosition = expanded
            ? GraphLayout.Center(layout.Containers.First(container => container.Module.Path == path).Box)
            : layout.Nodes[path];
        customScale = scale;
        pan = oldPosition - ViewCenter - (newPosition - WorldCenter) * scale;
        InvalidateVisual();
        Edited?.Invoke();
        SetHover(expanded ? null : path, path);
    }

    private void SetHover(string? vertex, string? location)
    {
        if (hoveredVertex != vertex)
        {
            hoveredVertex = vertex;
            InvalidateVisual();
        }
        Hovered?.Invoke(location);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double current = Scale;
        double next = Math.Clamp(current * Math.Pow(1.2, e.Delta / 120.0), Math.Min(FitScale / 4, current), Math.Max(32, current));
        var anchor = e.GetPosition(this) - ViewCenter;
        pan = anchor + (pan - anchor) * (next / current);
        customScale = next;
        UpdateHover(e.GetPosition(this));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        press = lastDrag = point;
        pressedLeaf = HitLeaf(point);
        dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (press is Point start)
        {
            if (dragged || (point - start).Length >= 4)
            {
                dragged = true;
                if (pressedLeaf is null)
                {
                    pan += point - lastDrag;
                    lastDrag = point;
                    SetHover(null, null);
                    InvalidateVisual();
                }
            }
            return;
        }
        UpdateHover(point);
    }

    private void UpdateHover(Point point)
    {
        var vertex = HitLeaf(point, includeExternal: true);
        SetHover(vertex, vertex ?? HitContainer(point));
    }

    protected override void OnMouseLeave(MouseEventArgs e) => SetHover(null, null);

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        press = null;
        pressedLeaf = null;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        string? path = !dragged && press is not null ? pressedLeaf : null;
        ReleaseMouseCapture();
        if (path is not null && HitLeaf(e.GetPosition(this)) == path)
        {
            var anchor = Screen(layout.Nodes[path], Scale);
            try
            {
                Model.Expand(path);
                RefreshAt(path, anchor, true);
            }
            catch (GraphBudgetException)
            {
                BudgetExceeded?.Invoke();
            }
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (press is not null) return;
        var point = e.GetPosition(this);
        string? leaf = HitLeaf(point);
        string? path = leaf is null ? HitContainer(point) : leaf[..leaf.LastIndexOf('/')];
        if (path is not null && path != "root")
        {
            Model.Collapse(path);
            RefreshAt(path, point, false);
        }
        e.Handled = true;
    }
}
