using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MathGraph.PortFractal.Lib;

namespace MathGraph.PortFractal.Wpf;

internal sealed class GraphView : FrameworkElement
{
    private const double ColumnSpacing = 164;
    private const double RowSpacing = 48;
    private const double TopMargin = 46;
    private const double Radius = 7;
    private static readonly Typeface LabelTypeface = new("Segoe UI");
    private static readonly Pen EdgePen = CreatePen(Color.FromArgb(110, 52, 90, 118));
    private DependencyGraph? graph;
    private Vertex[][] columns = [];

    internal void SetGraph(DependencyGraph? value)
    {
        graph = value;
        columns = value?.Vertices.GroupBy(vertex => vertex.Layer).OrderBy(group => group.Key)
            .Select(group => group.ToArray()).ToArray() ?? [];
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => columns.Length == 0
        ? new Size(0, 0)
        : new Size(columns.Length * ColumnSpacing, TopMargin + columns.Max(column => column.Length) * RowSpacing);

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (graph is null)
            return;

        var positions = new Dictionary<string, Point>(StringComparer.Ordinal);
        int maxRows = columns.Max(column => column.Length);
        for (int column = 0; column < columns.Length; column++)
        {
            var vertices = columns[column];
            double x = (column + 0.5) * ColumnSpacing;
            double top = TopMargin + (maxRows - vertices.Length) * RowSpacing / 2;
            for (int row = 0; row < vertices.Length; row++)
                positions.Add(vertices[row].Address, new Point(x, top + row * RowSpacing));
        }

        foreach (var edge in graph.Edges)
        {
            Point source = positions[edge.Source.VertexAddress];
            Point target = positions[edge.Target.VertexAddress];
            Vector direction = target - source;
            direction.Normalize();
            Vector normal = new(-direction.Y, direction.X);
            Point tip = target - direction * Radius;
            Point tail = tip - direction * 8;
            context.DrawLine(EdgePen, source + direction * Radius, tip);
            context.DrawLine(EdgePen, tip, tail + normal * 3);
            context.DrawLine(EdgePen, tip, tail - normal * 3);
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var column in columns)
        {
            var first = column[0];
            string heading = first.Kind switch
            {
                VertexKind.ExternalSource => Text("SourceLayer"),
                VertexKind.ExternalTerminal => Text("TerminalLayer"),
                _ => Text("LeafLayer", first.Layer)
            };
            DrawLabel(heading, positions[first.Address].X, 10, 14, false);

            foreach (var vertex in column)
            {
                Point point = positions[vertex.Address];
                var brush = vertex.Kind == VertexKind.Leaf ? Brushes.DodgerBlue : Brushes.DarkSlateGray;
                context.DrawEllipse(brush, null, point, Radius, Radius);
                string label = vertex.Kind switch
                {
                    VertexKind.ExternalSource => Text("SourceLabel", vertex.Index),
                    VertexKind.ExternalTerminal => Text("TerminalLabel", vertex.Index),
                    _ => Text("LeafAddress", vertex.Address)
                };
                DrawLabel(label, point.X, point.Y + Radius + 2, 11, true);
            }
        }

        void DrawLabel(string text, double x, double y, double size, bool background)
        {
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                LabelTypeface, size, Brushes.Black, pixelsPerDip);
            var origin = new Point(x - label.Width / 2, y);
            if (background)
                context.DrawRectangle(Brushes.White, null, new Rect(origin, new Size(label.Width, label.Height)));
            context.DrawText(label, origin);
        }
    }

    private string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);

    private static Pen CreatePen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1);
        pen.Freeze();
        return pen;
    }
}
