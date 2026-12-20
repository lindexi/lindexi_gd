using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.PortSkeleton.Lib;

namespace MathGraph.PortSkeleton.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private static readonly Pen FramePen = CreatePen(Brushes.SlateGray, 1);
    private static readonly Pen FirstPen = CreatePen(Brushes.SteelBlue, 1.7);
    private static readonly Pen CorePen = CreatePen(Brushes.MediumPurple, 1.7);
    private static readonly Pen LastPen = CreatePen(Brushes.DarkOrange, 1.7);
    private static readonly Pen EdgePen = CreatePen(Brushes.LightSlateGray, 1);
    private static readonly Pen MutedPen = CreatePen(Brushes.LightGray, 1);
    private static readonly Pen InputPen = CreatePen(Brushes.DarkViolet, 2);
    private static readonly Pen OutputPen = CreatePen(Brushes.SeaGreen, 2);
    private ChannelLayout layout;
    private double? customScale;
    private Vector pan;
    private string? hoveredLeaf;
    private string? pressedLeaf;
    private Point? press;
    private Vector startPan;
    private bool dragged;

    internal PortGraph Model { get; private set; } = new();
    internal event Action? Edited;
    internal event Action? BudgetExceeded;
    internal event Action<string?>? Hovered;

    internal GraphView()
    {
        layout = new(Model);
        ClipToBounds = true;
        SizeChanged += (_, _) => InvalidateVisual();
    }

    private Point ViewCenter => new(ActualWidth / 2, ActualHeight / 2);
    private Point WorldCenter => new(layout.Extent.Width / 2, layout.Extent.Height / 2);
    private double FitScale => Math.Max(0.0001, Math.Min((ActualWidth - 24) / layout.Extent.Width, (ActualHeight - 24) / layout.Extent.Height));
    private double Scale => customScale ?? FitScale;
    private Point Screen(Point point) => ViewCenter + pan + (point - WorldCenter) * Scale;
    private Rect Screen(Rect box) => new(Screen(box.TopLeft), Screen(box.BottomRight));

    internal void Reset(PortGraph model)
    {
        Model = model;
        layout = new(model);
        Fit();
        Edited?.Invoke();
    }

    internal void Fit()
    {
        customScale = null;
        pan = default;
        UpdateHover(IsMouseOver ? Mouse.GetPosition(this) : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var view = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.White, null, view);
        foreach (var (module, box) in layout.Frames)
        {
            var rect = Screen(box);
            if (!view.IntersectsWith(rect)) continue;
            dc.DrawRoundedRectangle(Brushes.GhostWhite, FramePen, rect, 4, 4);
            string title = MainWindow.Format("Frame", ShortName(module.Path), module.Layers[0].Count,
                module.Layers[1].Count, module.Layers[2].Count);
            DrawText(dc, title, rect.TopLeft + new Vector(6, 4) * Math.Min(Scale, 1), false,
                Math.Min(13, 13 * Scale), rect.Width - 10);
        }

        foreach (var route in layout.Routes)
            DrawRoute(dc, route, hoveredLeaf is null ? EdgePen : MutedPen);
        if (hoveredLeaf is not null)
        {
            foreach (var route in layout.Routes)
            {
                if (route.Edge.Source.Vertex == hoveredLeaf) DrawRoute(dc, route, OutputPen);
                if (route.Edge.Target.Vertex == hoveredLeaf) DrawRoute(dc, route, InputPen);
            }
        }

        double radius = ChannelLayout.Radius * Scale;
        view.Inflate(radius, radius);
        foreach (var (path, center) in layout.Nodes)
        {
            var point = Screen(center);
            if (!view.Contains(point)) continue;
            var pen = Model.Vertices[path].Role switch
            {
                VertexRole.First => FirstPen,
                VertexRole.Core => CorePen,
                VertexRole.Last => LastPen,
                _ => FramePen
            };
            dc.DrawEllipse(hoveredLeaf == path ? Brushes.LightYellow : Brushes.White, pen, point, radius, radius);
            DrawText(dc, ShortName(path), point, true, Math.Min(13, 12 * Scale), 2 * radius);
        }
    }

    private void DrawRoute(DrawingContext dc, ChannelLayout.Route route, Pen pen)
    {
        var start = Screen(route.Start);
        var exit = Screen(route.Exit);
        var entry = Screen(route.Entry);
        var end = Screen(route.End);
        dc.DrawLine(pen, start, exit);
        dc.DrawLine(pen, exit, entry);
        dc.DrawLine(pen, entry, end);
        var direction = entry - exit;
        double size = Math.Min(6, Math.Min(7 * Scale, direction.Length / 3));
        if (size < 1) return;
        var tip = exit + direction * 0.74;
        direction.Normalize();
        var wing = new Vector(-direction.Y, direction.X) * (size * 0.5);
        dc.DrawLine(pen, tip - direction * size + wing, tip);
        dc.DrawLine(pen, tip - direction * size - wing, tip);
    }

    private void DrawText(DrawingContext dc, string label, Point anchor, bool centered, double size, double width)
    {
        if (size < 6) return;
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelTypeface,
            size, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.Width > width) return;
        dc.DrawText(text, centered ? anchor - new Vector(text.Width / 2, text.Height / 2) : anchor);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var point = e.GetPosition(this);
        double current = Scale;
        double next = Math.Clamp(current * Math.Pow(1.2, e.Delta / 120.0), Math.Min(FitScale / 4, current), Math.Max(32, current));
        var anchor = point - ViewCenter;
        pan = anchor + (pan - anchor) * (next / current);
        customScale = next;
        UpdateHover(point);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (!CaptureMouse()) return;
        press = point;
        pressedLeaf = HitVertex(point);
        startPan = pan;
        dragged = false;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (press is { } origin)
        {
            var delta = point - origin;
            dragged |= Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;
            if (dragged && pressedLeaf is null) pan = startPan + delta;
        }
        UpdateHover(point);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        press = null;
        pressedLeaf = null;
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e) => UpdateHover(null);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (press is null) return;
        var path = pressedLeaf;
        var point = e.GetPosition(this);
        ReleaseMouseCapture();
        if (!dragged && path is not null && path == HitVertex(point) && !Model.Vertices[path].IsExternal)
        {
            var anchor = Screen(layout.Nodes[path]);
            if (Model.TryExpand(path)) Refresh(path, anchor, true);
            else BudgetExceeded?.Invoke();
        }
        UpdateHover(point);
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        var vertex = HitVertex(point);
        if (vertex is not null && Model.Vertices[vertex].IsExternal) return;
        var frame = HitFrame(point);
        if (frame is not { } hit || hit.Module.Path == PortGraph.Root) return;
        var anchor = Screen(ChannelLayout.Center(hit.Box));
        Model.Collapse(hit.Module.Path);
        Refresh(hit.Module.Path, anchor, false);
        UpdateHover(point);
        e.Handled = true;
    }

    private void Refresh(string path, Point anchor, bool expanded)
    {
        double scale = Scale;
        layout = new(Model);
        var center = expanded ? ChannelLayout.Center(layout.Frames.First(frame => frame.Module.Path == path).Box) : layout.Nodes[path];
        customScale = scale;
        pan = anchor - ViewCenter - (center - WorldCenter) * scale;
        Edited?.Invoke();
    }

    private string? HitVertex(Point point)
    {
        double distance = Math.Max(4, ChannelLayout.Radius * Scale);
        string? best = null;
        foreach (var (path, center) in layout.Nodes)
        {
            double candidate = (Screen(center) - point).Length;
            if (candidate > distance) continue;
            distance = candidate;
            best = path;
        }
        return best;
    }

    private (Module Module, Rect Box)? HitFrame(Point point)
    {
        for (int i = layout.Frames.Count - 1; i >= 0; i--)
            if (Screen(layout.Frames[i].Box).Contains(point)) return layout.Frames[i];
        return null;
    }

    private void UpdateHover(Point? point)
    {
        hoveredLeaf = point is { } position ? HitVertex(position) : null;
        Hovered?.Invoke(hoveredLeaf ?? (point is { } p ? HitFrame(p)?.Module.Path : null));
        InvalidateVisual();
    }

    private static string ShortName(string address) => address[(address.LastIndexOf('/') + 1)..];

    private static Pen CreatePen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }
}
