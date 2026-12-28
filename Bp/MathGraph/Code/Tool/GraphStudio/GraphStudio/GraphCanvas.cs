using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphStudio;

internal enum GraphTool { Select, Vertex, Directed, Undirected, Text }

internal sealed partial class GraphCanvas : FrameworkElement
{
    private enum Gesture { None, Pan, Box, Move, Connect, Resize }

    private static readonly Brush Accent = BrushFor(0xFF0078D4);
    private static readonly Brush TextInk = BrushFor(0xFF142439);
    private static readonly Brush LabelFill = BrushFor(0xFFF4F8FC);
    private static readonly Brush BoxFill = BrushFor(0x2678B7EF);
    private static readonly Pen AlignmentPen = CreateAlignmentPen();
    private readonly Dictionary<Guid, EdgePath> _paths = [];
    private readonly Dictionary<Guid, Vertex> _moving = [];
    private Gesture _gesture;
    private MouseButton _panButton;
    private Point _start;
    private Point _pointer;
    private Guid? _origin;
    private VertexAlignment.Result _alignment;
    private bool _dragged;
    private GraphTool _tool;

    internal GraphCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        AutomationPropertiesSetup();
    }

    private void AutomationPropertiesSetup() => System.Windows.Automation.AutomationProperties.SetName(this, Strings.Get("AppTitle"));

    internal GraphDocument Document { get; private set; } = new();
    internal Viewport View { get; private set; } = new();
    internal HashSet<Guid> Selection { get; } = [];
    internal event Action? SelectionChanged;
    internal event Action? DocumentChanged;

    internal GraphTool Tool
    {
        get => _tool;
        set
        {
            EndGesture();
            _tool = value;
            Cursor = value == GraphTool.Select ? Cursors.Arrow : Cursors.Cross;
        }
    }

    internal void Load(GraphDocument document, bool resetView = true)
    {
        EndGesture();
        Document = document;
        if (resetView) View = new();
        RefreshProjection();
        if (resetView) SetSelection([]);
        else PruneSelection();
    }

    internal void Refresh() => RefreshProjection();

    private void RefreshProjection()
    {
        _projection = new GraphProjection(Document);
        _paths.Clear();
        var projected = Document.Edges.Values.Select(edge => edge with
        {
            From = _projection.Endpoint(edge.From).Id, To = _projection.Endpoint(edge.To).Id
        });
        foreach (var group in projected.Where(edge => edge.From != edge.To).GroupBy(GraphGeometry.Pair))
        {
            var first = Document.Vertices[group.Key.Item1];
            var second = Document.Vertices[group.Key.Item2];
            var edges = group.ToArray();
            double widest = edges.Max(edge => edge.Width);
            double laneStep = Math.Max(28, widest * 2 + 20);
            for (int i = 0; i < edges.Length; i++)
            {
                var edge = edges[i];
                _paths.Add(edge.Id, GraphGeometry.Route(first, second, edge.From != first.Id, edge.Directed,
                    edge.Width, (i - (edges.Length - 1) / 2d) * laneStep));
            }
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        drawing.PushTransform(new MatrixTransform(View.Matrix));
        DrawContainers(drawing);
        foreach (var (pathId, path) in _paths)
        {
            var edge = Document.Edges[pathId];
            var color = BrushFor(edge.Color);
            if (Selection.Contains(edge.Id)) drawing.DrawGeometry(null, new Pen(Accent, edge.Width + 4), path.Line);
            drawing.DrawGeometry(null, Stroke(color, edge.Width, edge.Dashed), path.Line);
            if (path.Arrow is not null) drawing.DrawGeometry(color, Selection.Contains(edge.Id) ? new Pen(Accent, 1) : null, path.Arrow);
        }

        Vertex? target = null;
        if (_gesture == Gesture.Connect && _origin is Guid id)
        {
            var start = Document.Vertices[id];
            var end = View.ToWorld(_pointer);
            target = HitVertex(end, id);
            if (target is not null)
            {
                var preview = GraphGeometry.Route(start, target, false, Tool == GraphTool.Directed, 2, 0);
                drawing.DrawGeometry(null, new Pen(Accent, 2), preview.Line);
                if (preview.Arrow is not null) drawing.DrawGeometry(Accent, null, preview.Arrow);
            }
            else drawing.DrawLine(new Pen(Accent, 2) { DashStyle = DashStyles.Dash }, start.Position, end);
        }

        foreach (var (edgeId, edgePath) in _paths)
        {
            var edge = Document.Edges[edgeId];
            if (edge.Text.Length == 0) continue;
            var text = Format(edge.Text, edge.FontSize);
            var label = edgePath.Label;
            var origin = new Point(label.X - text.Width / 2, label.Y - text.Height / 2);
            var bounds = new Rect(origin, new Size(text.Width, text.Height));
            bounds.Inflate(3, 1);
            drawing.DrawRoundedRectangle(LabelFill, null, bounds, 3, 3);
            drawing.DrawText(text, origin);
        }

        foreach (var vertex in _projection.Visible)
        {
            if (GraphGeometry.IsExpanded(vertex)) continue;
            double radius = GraphGeometry.Radius;
            if (Selection.Contains(vertex.Id) || target?.Id == vertex.Id)
                drawing.DrawEllipse(null, new Pen(Accent, 2), vertex.Position,
                    radius + (vertex.HasBorder ? vertex.BorderWidth / 2 : 0) + 3,
                    radius + (vertex.HasBorder ? vertex.BorderWidth / 2 : 0) + 3);
            drawing.DrawEllipse(BrushFor(vertex.Fill), vertex.HasBorder ? Stroke(BrushFor(vertex.Border), vertex.BorderWidth, vertex.Dashed) : null,
                vertex.Position, radius, radius);
            if (vertex.Text.Length != 0)
            {
                var fill = ColorFrom(vertex.Fill);
                var text = Format(vertex.Text, vertex.FontSize, fill.A > 128 && .2126 * fill.R + .7152 * fill.G + .0722 * fill.B < 118 ? Brushes.White : null);
                drawing.DrawText(text, new Point(vertex.X - text.Width / 2, vertex.Y - text.Height / 2));
            }
        }
        DrawCanvasObjects(drawing, target);
        drawing.Pop();
        DrawAlignmentGuides(drawing);
        if (_gesture == Gesture.Box && _dragged)
            drawing.DrawRectangle(BoxFill, new Pen(Accent, 1), new Rect(_start, _pointer));
    }

    private void DrawAlignmentGuides(DrawingContext drawing)
    {
        if (_alignment.XReference is null && _alignment.YReference is null) return;
        var anchor = View.ToScreen(_alignment.Anchor);
        const double extension = 8;
        if (_alignment.XReference is Vertex xReference)
        {
            double y = View.ToScreen(xReference.Position).Y;
            drawing.DrawLine(AlignmentPen, new Point(anchor.X, Math.Max(0, Math.Min(y, anchor.Y) - extension)),
                new Point(anchor.X, Math.Min(ActualHeight, Math.Max(y, anchor.Y) + extension)));
        }
        if (_alignment.YReference is Vertex yReference)
        {
            double x = View.ToScreen(yReference.Position).X;
            drawing.DrawLine(AlignmentPen, new Point(Math.Max(0, Math.Min(x, anchor.X) - extension), anchor.Y),
                new Point(Math.Min(ActualWidth, Math.Max(x, anchor.X) + extension), anchor.Y));
        }
    }

    private static Pen CreateAlignmentPen()
    {
        var pen = new Pen(Accent, 1) { DashStyle = DashStyles.Dash };
        pen.Freeze();
        return pen;
    }

    private FormattedText Format(string value, double size, Brush? ink = null) => new(value, CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, ink ?? TextInk, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Color ColorFrom(uint color) => Color.FromArgb((byte)(color >> 24), (byte)(color >> 16), (byte)(color >> 8), (byte)color);

    private static Brush BrushFor(uint color)
    {
        var brush = new SolidColorBrush(ColorFrom(color));
        brush.Freeze();
        return brush;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_gesture != Gesture.None) return;
        if (View.Zoom(e.GetPosition(this), e.Delta / 120d, RenderSize)) InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (_gesture != Gesture.None) return;
        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _pointer = e.GetPosition(this);
            _panButton = e.ChangedButton;
            Begin(Gesture.Pan);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        Focus();
        e.Handled = true;
        _start = _pointer = e.GetPosition(this);
        var position = View.ToWorld(_start);
        var vertex = HitVertex(position);
        switch (Tool)
        {
            case GraphTool.Vertex:
                if (GraphDocument.ValidPosition(position))
                {
                    Document.AddVertex(position);
                    Changed();
                }
                break;
            case GraphTool.Directed:
            case GraphTool.Undirected:
                if (vertex is not null && Begin(Gesture.Connect)) _origin = vertex.Id;
                break;
            case GraphTool.Text:
                if (GraphDocument.ValidPosition(position)) TextRequested?.Invoke(position);
                break;
            default:
                SelectAt(position, vertex, e.ClickCount);
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) => UpdatePointer(e.GetPosition(this));

    private void UpdatePointer(Point position)
    {
        if (_gesture == Gesture.None) return;
        var delta = position - _pointer;
        _pointer = position;
        var distance = position - _start;
        _dragged |= Math.Abs(distance.X) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(distance.Y) >= SystemParameters.MinimumVerticalDragDistance;
        switch (_gesture)
        {
            case Gesture.Pan:
                View.Pan(delta, RenderSize);
                break;
            case Gesture.Move when _dragged:
                MoveObjects(distance / View.Scale, Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt));
                break;
            case Gesture.Resize when _dragged:
                ResizeContainer(distance / View.Scale);
                break;
        }
        InvalidateVisual();
    }

    internal bool UpdateMoveForAlt()
    {
        if (_gesture != Gesture.Move || !_dragged) return false;
        UpdatePointer(_pointer);
        return true;
    }

    private void MoveObjects(Vector freeShift, bool bypass)
    {
        Vertex? anchor = _origin is Guid id ? _moving[id] : null;
        var alignment = anchor is null ? new VertexAlignment.Result(default, freeShift, null, null) :
            VertexAlignment.Resolve(anchor, freeShift, _moving, Document, View, RenderSize, bypass, _projection);
        // Use the reference coordinates directly for the anchor: subtracting
        // and re-adding a large origin can round away the exact alignment.
        Point Destination(Vertex vertex) => vertex.Id == anchor?.Id ? alignment.Anchor : vertex.Position + alignment.Shift;

        foreach (var vertex in _moving.Values)
            if (!GraphDocument.ValidPosition(Destination(vertex)))
            {
                _alignment = default;
                return;
            }

        foreach (var text in _movingTexts)
            if (!GraphDocument.ValidPosition(text.Position + alignment.Shift)) { _alignment = default; return; }
        _alignment = alignment;
        bool moved = false;
        foreach (var vertex in _moving.Values)
        {
            var position = Destination(vertex);
            var current = Document.Vertices[vertex.Id];
            if (current.Position != position)
                moved |= Document.Replace(current with { X = position.X, Y = position.Y });
        }
        foreach (var text in _movingTexts)
        {
            var position = text.Position + alignment.Shift;
            moved |= Document.Replace(text with { X = position.X, Y = position.Y });
        }
        if (moved) RefreshProjection();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_gesture == Gesture.None || e.ChangedButton != (_gesture == Gesture.Pan ? _panButton : MouseButton.Left)) return;
        UpdatePointer(e.GetPosition(this));
        if (_gesture == Gesture.Move)
        {
            if (_dragged) ApplyDrop();
            else if (_pressedVertex is Guid pressed && !Selection.Contains(pressed)) SetSelection([pressed]);
        }
        if (_gesture == Gesture.Box)
            SetSelection(_dragged ? BoxSelection() : []);
        if (_gesture == Gesture.Connect && _origin is Guid origin && new Rect(RenderSize).Contains(_pointer) &&
            HitVertex(View.ToWorld(_pointer), origin) is Vertex target && Document.AddEdge(origin, target.Id, Tool == GraphTool.Directed) is not null)
            Changed();
        EndGesture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndGesture();
    }

    internal bool CancelGesture()
    {
        if (_gesture == Gesture.None) return false;
        EndGesture();
        return true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Delete && _gesture == Gesture.None && Selection.Count > 0)
        {
            if (Document.Delete(Selection)) Changed();
            SetSelection([]);
            e.Handled = true;
        }
    }

    private bool Begin(Gesture gesture)
    {
        if (!CaptureMouse()) return false;
        _gesture = gesture;
        _dragged = false;
        return true;
    }

    private void EndGesture()
    {
        if (_gesture == Gesture.None) return;
        bool commit = _dragged && _gesture is Gesture.Move or Gesture.Resize;
        _gesture = Gesture.None;
        _origin = null;
        _alignment = default;
        _moving.Clear();
        _movingRoots.Clear();
        _movingTexts = [];
        _resizeVertex = null;
        _pressedVertex = null;
        if (commit) Changed();
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    private Vertex? HitVertex(Point point, Guid? except = null)
    {
        for (int i = _projection.Visible.Length - 1; i >= 0; i--)
        {
            var vertex = _projection.Visible[i];
            if (vertex.Id != except && GraphGeometry.IsPort(vertex, point, Math.Min(5 / View.Scale, 8))) return vertex;
        }
        return null;
    }

    private Guid? HitEdge(Point point)
    {
        Edge? nearest = null;
        foreach (var edge in Document.Edges.Values.Reverse())
        {
            if (!_paths.TryGetValue(edge.Id, out var path)) continue;
            if (path.Arrow?.FillContains(point) == true || path.Line.StrokeContains(new Pen(Brushes.Black, edge.Width), point)) return edge.Id;
            if (nearest is null && path.Line.StrokeContains(new Pen(Brushes.Black, edge.Width + Math.Min(32, 8 / View.Scale)), point)) nearest = edge;
        }
        return nearest?.Id;
    }

    private IEnumerable<Guid> BoxSelection()
    {
        var bounds = new Rect(View.ToWorld(_start), View.ToWorld(_pointer));
        if (bounds.Width == 0) bounds.Inflate(0.5 / View.Scale, 0);
        if (bounds.Height == 0) bounds.Inflate(0, 0.5 / View.Scale);
        var area = new RectangleGeometry(bounds);
        foreach (var text in Document.Texts.Values)
            if (bounds.IntersectsWith(TextBounds(text))) yield return text.Id;
        foreach (var vertex in _projection.Visible)
            if (GraphGeometry.Intersects(GraphGeometry.SelectableOutline(vertex), area)) yield return vertex.Id;
        foreach (var edge in Document.Edges.Values)
        {
            if (!_paths.TryGetValue(edge.Id, out var path)) continue;
            if (GraphGeometry.Intersects(path.Line.GetWidenedPathGeometry(new Pen(Brushes.Black, edge.Width)), area) ||
                (path.Arrow is not null && GraphGeometry.Intersects(path.Arrow, area))) yield return edge.Id;
        }
    }

    private void SetSelection(IEnumerable<Guid> ids)
    {
        Selection.Clear();
        Selection.UnionWith(ids);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    private void Changed()
    {
        RefreshProjection();
        DocumentChanged?.Invoke();
    }
}
