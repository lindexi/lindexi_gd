using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GraphStudio;

internal sealed partial class GraphCanvas
{
    private GraphProjection _projection = new(new GraphDocument());
    private readonly HashSet<Guid> _movingRoots = [];
    private CanvasText[] _movingTexts = [];
    private Guid? _pressedVertex;
    private Vertex? _resizeVertex;
    private Rect _resizeMembers;
    private int _resizeCorner;

    internal event Action<Point>? TextRequested;
    internal event Action<CanvasText>? TextEditRequested;

    internal void EditSelectedText(Guid id) => TextEditRequested?.Invoke(Document.Texts[id]);

    internal void SubmitText(Point position, string value, CanvasText? existing)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (existing is null)
        {
            var text = Document.AddText(position, value);
            Changed();
            SetSelection([text.Id]);
        }
        else if (Document.Texts.TryGetValue(existing.Id, out var current) && Document.Replace(current with { Text = value }))
        {
            Changed();
            SelectionChanged?.Invoke();
        }
    }

    private void SelectAt(Point position, Vertex? vertex, int clickCount)
    {
        var text = Document.Texts.Values.Reverse().FirstOrDefault(t => TextBounds(t).Contains(position));
        if (text is not null)
        {
            if (!Selection.Contains(text.Id)) SetSelection([text.Id]);
            if (clickCount == 2) TextEditRequested?.Invoke(text);
            else StartMove(null);
            return;
        }
        for (int i = _projection.Visible.Length - 1; i >= 0; i--)
        {
            var container = _projection.Visible[i];
            if (container.Container is not { Collapsed: false } || !Selection.Contains(container.Id)) continue;
            var frame = GraphGeometry.Frame(container);
            for (int corner = 0; corner < 4; corner++)
            {
                if (!Handle(frame, corner).Contains(position)) continue;
                if (Begin(Gesture.Resize))
                {
                    _resizeVertex = container;
                    _resizeCorner = corner;
                    _resizeMembers = Rect.Empty;
                    foreach (var member in _projection.Visible)
                        if (member.Parent == container.Id) _resizeMembers.Union(GraphGeometry.Outline(member).Bounds);
                }
                return;
            }
        }
        if (vertex is not null)
        {
            if (vertex.Container is Container container && ToggleBounds(vertex).Contains(position))
            {
                Document.Replace(vertex with { Container = container with { Collapsed = !container.Collapsed } });
                Changed();
                PruneSelection();
                return;
            }
            if (!Selection.Contains(vertex.Id) && !Document.Ancestors(vertex).Any(Selection.Contains)) SetSelection([vertex.Id]);
            StartMove(vertex);
        }
        else if (HitEdge(position) is Guid edge) SetSelection([edge]);
        else Begin(Gesture.Box);
    }

    private void StartMove(Vertex? pressed)
    {
        if (!Begin(Gesture.Move)) return;
        _movingRoots.UnionWith(GraphProjection.Roots(Document, Selection));
        _pressedVertex = pressed?.Id;
        if (pressed is not null)
            _origin = _movingRoots.Contains(pressed.Id) ? pressed.Id : Document.Ancestors(pressed).First(_movingRoots.Contains);
        foreach (var vertex in Document.Vertices.Values)
            if (_movingRoots.Contains(vertex.Id) || Document.Ancestors(vertex).Any(_movingRoots.Contains)) _moving.Add(vertex.Id, vertex);
        _movingTexts = Document.Texts.Values.Where(text => Selection.Contains(text.Id)).ToArray();
    }

    private void ApplyDrop()
    {
        foreach (var id in _movingRoots)
        {
            var vertex = Document.Vertices[id];
            var parent = _projection.Target(vertex.Position, _moving);
            if (parent != vertex.Parent) Document.Replace(vertex with { Parent = parent });
        }
    }

    private void ResizeContainer(Vector shift)
    {
        if (_resizeVertex is not Vertex vertex || vertex.Container is not Container container) return;
        var bounds = GraphGeometry.Resize(GraphGeometry.Frame(vertex), _resizeMembers, _resizeCorner, shift);
        var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        if (!GraphDocument.ValidPosition(center) || !GraphDocument.ValidSize(bounds.Width, bounds.Height)) return;
        if (Document.Replace(vertex with { X = center.X, Y = center.Y, Container = container with { Width = bounds.Width, Height = bounds.Height } }))
            RefreshProjection();
    }

    private void PruneSelection() => SetSelection(Selection.Where(id => Document.Texts.ContainsKey(id) || _paths.ContainsKey(id) ||
        (Document.Vertices.ContainsKey(id) && _projection.IsVisible(id))).ToArray());

    private Rect Handle(Rect frame, int corner)
    {
        double size = 7 / View.Scale;
        return new Rect(((corner & 1) == 0 ? frame.Left : frame.Right) - size / 2,
            ((corner & 2) == 0 ? frame.Top : frame.Bottom) - size / 2, size, size);
    }

    private static Rect ToggleBounds(Vertex vertex)
    {
        var frame = GraphGeometry.Frame(vertex);
        return GraphGeometry.IsExpanded(vertex) ? new Rect(frame.Left + 5, frame.Top + 5, 20, 20) :
            new Rect(frame.Left + 16, frame.Bottom - 15, 12, 12);
    }

    private static Pen Stroke(Brush brush, double width, bool dashed) => new(brush, width)
    {
        DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid
    };

    private void DrawContainers(DrawingContext drawing)
    {
        var targets = _dragged && _gesture == Gesture.Move ? _movingRoots.Select(id => _projection.Target(Document.Vertices[id].Position, _moving)).ToHashSet() : null;
        foreach (var vertex in _projection.Visible)
        {
            if (!GraphGeometry.IsExpanded(vertex)) continue;
            var frame = GraphGeometry.Frame(vertex);
            var fill = ColorFrom(vertex.Fill);
            fill.A = (byte)(fill.A / 2);
            drawing.DrawRectangle(new SolidColorBrush(fill), vertex.HasBorder ? Stroke(BrushFor(vertex.Border), vertex.BorderWidth, vertex.Dashed) : null, frame);
            if (targets?.Contains(vertex.Id) == true)
                drawing.DrawRectangle(BoxFill, new Pen(Accent, 2 / View.Scale), GraphGeometry.Content(vertex));
        }
    }

    private void DrawCanvasObjects(DrawingContext drawing, Vertex? target)
    {
        foreach (var vertex in _projection.Visible)
        {
            if (vertex.Container is not Container container) continue;
            var toggle = ToggleBounds(vertex);
            if (!container.Collapsed)
            {
                var frame = GraphGeometry.Frame(vertex);
                if (Selection.Contains(vertex.Id) || target?.Id == vertex.Id)
                    drawing.DrawRectangle(null, new Pen(Accent, 2 / View.Scale), frame);
                if (Selection.Contains(vertex.Id) && Tool == GraphTool.Select)
                    for (int corner = 0; corner < 4; corner++) drawing.DrawRectangle(Accent, null, Handle(frame, corner));
                var label = Format(vertex.Text, vertex.FontSize);
                label.MaxTextWidth = Math.Max(1, frame.Width - 35);
                label.MaxLineCount = 1;
                label.Trimming = TextTrimming.CharacterEllipsis;
                drawing.PushClip(new RectangleGeometry(new Rect(frame.Left, frame.Top, frame.Width, GraphGeometry.HeaderHeight)));
                drawing.DrawText(label, new Point(toggle.Right + 4, frame.Top + 4));
                drawing.Pop();
            }
            var center = new Point(toggle.X + toggle.Width / 2, toggle.Y + toggle.Height / 2);
            var pen = new Pen(TextInk, 1.5);
            if (container.Collapsed)
            {
                drawing.DrawLine(pen, center + new Vector(-2, -3), center + new Vector(2, 0));
                drawing.DrawLine(pen, center + new Vector(2, 0), center + new Vector(-2, 3));
            }
            else
            {
                drawing.DrawLine(pen, center + new Vector(-4, -2), center + new Vector(0, 2));
                drawing.DrawLine(pen, center + new Vector(0, 2), center + new Vector(4, -2));
            }
        }
        foreach (var text in Document.Texts.Values)
        {
            var formatted = Format(text.Text, text.FontSize, BrushFor(text.Color));
            if (Selection.Contains(text.Id)) drawing.DrawRectangle(null, Stroke(Accent, 1 / View.Scale, true), TextBounds(text, formatted));
            drawing.DrawText(formatted, text.Position);
        }
    }

    private Rect TextBounds(CanvasText text, FormattedText? formatted = null)
    {
        formatted ??= Format(text.Text, text.FontSize);
        return new Rect(text.Position, new Size(formatted.WidthIncludingTrailingWhitespace, formatted.Height));
    }
}
