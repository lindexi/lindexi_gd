using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.FeedbackFractal.Wpf.Model;

namespace MathGraph.FeedbackFractal.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private static readonly string[][] ForwardColumns = [["A", "B", "C"], ["F1", "F2", "R1", "R2"], ["D", "E"]];
    private static readonly string[][] ReverseColumns = [ForwardColumns[2], ForwardColumns[1], ForwardColumns[0]];
    private static readonly Pen ForwardPen = MakePen(Brushes.SteelBlue, false);
    private static readonly Pen FeedbackPen = MakePen(Brushes.Sienna, true);
    private static readonly Pen SelectedForwardPen = MakePen(Brushes.MidnightBlue, false, 2.4);
    private static readonly Pen SelectedFeedbackPen = MakePen(Brushes.DarkOrange, true, 2.4);
    private readonly Dictionary<string, Point> dots = [];
    private readonly Dictionary<string, Rect> boxes = [];
    private readonly Dictionary<string, Size> sizes = [];
    private readonly HashSet<Edge> highlighted = [];
    private Size world;
    private double scale = 1, zoom = 1;
    private Vector pan;
    private Point? down;
    private bool moved;
    private string? selected;

    internal FeedbackGraph Model { get; } = new();
    internal event Action<string?>? Changed;
    internal event Action<string?>? Selected;

    public GraphView()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => InvalidateVisual();
        RebuildLayout();
    }

    internal void Reset()
    {
        Model.Reset();
        Fit();
        Refresh(null);
    }

    internal void Collapse(string path)
    {
        Model.Collapse(path);
        Refresh(path);
    }

    internal void Select(string? path)
    {
        selected = path;
        highlighted.Clear();
        if (path is not null)
        {
            var boundary = Model.GetBoundary(path);
            var inputs = boundary.Inputs.ToHashSet();
            var outputs = boundary.Outputs.ToHashSet();
            highlighted.UnionWith(Model.Edges.Where(e => inputs.Contains(e.Target) || outputs.Contains(e.Source)));
        }
        InvalidateVisual();
    }

    private void Refresh(string? path)
    {
        RebuildLayout();
        Select(path);
        Changed?.Invoke(path);
    }

    internal void Fit()
    {
        zoom = 1;
        pan = default;
        InvalidateVisual();
    }

    internal void Zoom(double factor) => Zoom(factor, Center);
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);
    private double FitScale => 0.90 * Math.Min(ActualWidth / world.Width, ActualHeight / world.Height);
    private bool Safe(double value, Vector offset) => value > 0 && double.IsFinite(value) &&
        double.IsFinite(world.Width * value + ActualWidth + Math.Abs(offset.X)) &&
        double.IsFinite(world.Height * value + ActualHeight + Math.Abs(offset.Y));

    private void Zoom(double factor, Point anchor)
    {
        var next = zoom * factor;
        var offset = (anchor - Center) * (1 - factor) + pan * factor;
        if (!double.IsFinite(next) || !Safe(FitScale * next, offset)) return;
        zoom = next;
        pan = offset;
        InvalidateVisual();
    }

    private Point Screen(Point point) => Center + pan + (point - new Point(world.Width / 2, world.Height / 2)) * scale;
    private Rect Screen(Rect rect) => new(Screen(rect.TopLeft), Screen(rect.BottomRight));
    private string[][] Columns(string path) => Model.GetDegree(path).Incoming == 3 ? ForwardColumns : ReverseColumns;
    private static string LocalName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private void RebuildLayout()
    {
        dots.Clear(); boxes.Clear(); sizes.Clear();
        var modules = Model.ExpandedPaths.ToHashSet(StringComparer.Ordinal);
        var size = Measure("root", modules);
        world = new(size.Width + 160, size.Height + 80);
        Place("root", new Rect(80, 40, size.Width, size.Height), modules);
        var boundary = Model.GetBoundary("root");
        for (int i = 0; i < boundary.Inputs.Count; i++) dots[$"I{i + 1}"] = new(30, dots[boundary.Inputs[i].Id].Y);
        for (int i = 0; i < boundary.Outputs.Count; i++) dots[$"O{i + 1}"] = new(world.Width - 30, dots[boundary.Outputs[i].Id].Y);
    }

    private Size Measure(string path, HashSet<string> modules)
    {
        if (path != "root" && !modules.Contains(path)) return sizes[path] = new(62, 58);
        var columns = Columns(path);
        foreach (string name in columns.SelectMany(c => c)) Measure(path + "/" + name, modules);
        double width = columns.Sum(c => c.Max(n => sizes[path + "/" + n].Width)) + 244;
        double height = columns.Max(c => ColumnHeight(path, c)) + 68;
        return sizes[path] = new(width, height);
    }

    private double ColumnHeight(string path, string[] column) =>
        column.Select((name, i) => sizes[path + "/" + name].Height + GapAfter(i, column.Length)).Sum();

    private static double GapAfter(int i, int length) => i == length - 1 ? 0 : length == 4 && i == 1 ? 62 : 24;

    private void Place(string path, Rect rect, HashSet<string> modules)
    {
        if (path != "root" && !modules.Contains(path))
        {
            dots[path] = rect.TopLeft + new Vector(rect.Width / 2, rect.Height / 2);
            return;
        }
        if (path != "root") boxes.Add(path, rect);
        double x = rect.Left + 32;
        foreach (var column in Columns(path))
        {
            double width = column.Max(n => sizes[path + "/" + n].Width);
            double y = rect.Top + (rect.Height - ColumnHeight(path, column)) / 2;
            for (int i = 0; i < column.Length; i++)
            {
                string child = path + "/" + column[i];
                var size = sizes[child];
                Place(child, new Rect(x + (width - size.Width) / 2, y, size.Width, size.Height), modules);
                y += size.Height + GapAfter(i, column.Length);
            }
            x += width + 90;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        double next = FitScale * zoom;
        if (!Safe(next, pan)) return;
        scale = next;
        var viewport = new Rect(RenderSize);
        foreach (var (path, box) in boxes)
        {
            var rect = Screen(box);
            if (!rect.IntersectsWith(viewport)) continue;
            dc.DrawRoundedRectangle(Brushes.AliceBlue, new Pen(path == selected ? Brushes.OrangeRed : Brushes.LightSteelBlue, 1.5), rect, 8, 8);
            if (rect.Width > 36 && rect.Height > 24)
                Text(dc, LocalName(path) + (Model.GetDegree(path).Incoming == 3 ? " +" : " −"), rect.TopLeft + new Vector(17, 11), Brushes.SlateGray, 11);
        }
        foreach (var edge in Model.Edges)
            if (!highlighted.Contains(edge)) DrawEdge(dc, edge, false, viewport);
        foreach (var edge in highlighted) DrawEdge(dc, edge, true, viewport);
        foreach (var (id, point) in dots)
        {
            var center = Screen(point);
            double radius = Radius;
            if (!viewport.IntersectsWith(new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius))) continue;
            bool leaf = id.StartsWith("root/", StringComparison.Ordinal);
            var outline = id == selected ? Brushes.OrangeRed : leaf ? Brushes.SteelBlue : Brushes.SlateGray;
            if (leaf) dc.DrawEllipse(Brushes.White, new Pen(outline, 1.7), center, radius, radius);
            else dc.DrawRoundedRectangle(Brushes.White, new Pen(outline, 1.5), new Rect(center.X - radius, center.Y - radius, 2 * radius, 2 * radius), 4, 4);
            if (scale >= 0.35) Text(dc, LocalName(id), center, Brushes.MidnightBlue, 12);
            if (leaf && scale >= 0.60)
            {
                var degree = Model.GetDegree(id);
                Text(dc, $"({degree.Incoming},{degree.Outgoing})", center + new Vector(0, radius + 9), Brushes.SlateGray, 10);
            }
        }
    }

    private double Radius => Math.Max(1.5, 16 * scale);

    private void DrawEdge(DrawingContext dc, Edge edge, bool emphasized, Rect viewport)
    {
        double sign = edge.IsFeedback ? -1 : 1;
        double radius = Radius;
        Point a = Endpoint(edge.Source, sign), b = Endpoint(edge.Target, -sign);
        double dx = Math.Abs(b.X - a.X);
        double reach = Math.Min(dx * 0.35, 78 * scale);
        double bend = edge.IsFeedback ? Math.Min(dx * 0.3, (20 + 5 * (edge.Source.Index + edge.Target.Index)) * scale) : 0;
        var c1 = a + new Vector(sign * reach, bend);
        var c2 = b - new Vector(sign * reach, -bend);
        var bounds = new Rect(a, b);
        bounds.Union(c1); bounds.Union(c2); bounds.Inflate(9, 9);
        if (!bounds.IntersectsWith(viewport) || dx < 1) return;
        var pen = (edge.IsFeedback, emphasized) switch
        {
            (true, true) => SelectedFeedbackPen,
            (true, false) => FeedbackPen,
            (false, true) => SelectedForwardPen,
            _ => ForwardPen
        };
        var curve = new StreamGeometry();
        using (var ctx = curve.Open())
        {
            ctx.BeginFigure(a, false, false);
            ctx.BezierTo(c1, c2, b, true, false);
        }
        dc.DrawGeometry(null, pen, curve);
        var direction = b - c2;
        direction.Normalize();
        var side = new Vector(-direction.Y, direction.X);
        double arrow = Math.Min(8, dx / 4);
        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(b, true, true);
            ctx.LineTo(b - direction * arrow + side * arrow / 2, true, false);
            ctx.LineTo(b - direction * arrow - side * arrow / 2, true, false);
        }
        dc.DrawGeometry(pen.Brush, null, head);

        Point Endpoint(Port port, double horizontal)
        {
            double dy = (port.Index - 1) * radius * 0.43;
            return Screen(dots[port.Id]) + new Vector(horizontal * Math.Sqrt(radius * radius - dy * dy), dy);
        }
    }

    private static Pen MakePen(Brush brush, bool dashed, double width = 1.35)
    {
        var pen = new Pen(brush, width);
        if (dashed) pen.DashStyle = DashStyles.Dash;
        pen.Freeze();
        return pen;
    }

    private void Text(DrawingContext dc, string text, Point center, Brush brush, double size)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted, center - new Vector(formatted.Width / 2, formatted.Height / 2));
    }

    private string? HitLeaf(Point point) => dots.Where(d => d.Key.StartsWith("root/", StringComparison.Ordinal))
        .Select(d => (d.Key, Distance: (Screen(d.Value) - point).Length)).Where(d => d.Distance <= Math.Max(7, Radius))
        .OrderBy(d => d.Distance).Select(d => d.Key).FirstOrDefault();

    private string? HitModule(Point point) => boxes.Where(b => Screen(b.Value).Contains(point))
        .OrderByDescending(b => b.Key.Length).Select(b => b.Key).FirstOrDefault();

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        string? leaf = HitLeaf(point);
        string? path = leaf is null ? HitModule(point) : leaf[..leaf.LastIndexOf('/')];
        if (path is not null && path != "root") Collapse(path);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (CaptureMouse()) down = e.GetPosition(this);
        moved = false;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        down = null;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (down is not Point start) return;
        var now = e.GetPosition(this);
        if (!moved && (now - start).Length < 4) return;
        var offset = pan + (now - start);
        if (Safe(scale, offset)) pan = offset;
        down = now;
        moved = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        bool clicked = down is not null && !moved;
        ReleaseMouseCapture();
        if (!clicked) return;
        var point = e.GetPosition(this);
        if (HitLeaf(point) is string leaf)
        {
            Model.Expand(leaf);
            Refresh(leaf);
        }
        else Selected?.Invoke(HitModule(point));
    }
}
