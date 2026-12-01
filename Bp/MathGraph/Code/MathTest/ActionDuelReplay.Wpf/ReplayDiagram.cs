using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MathGraph.ActionDuelReplay;

internal enum DiagramKind { Root, Operator, Expansion }

internal static class ReplayDiagram
{
    private const double Width = 540;
    private const double Height = 184;
    private static readonly (int From, int To)[] TemplateEdges = [(0, 2), (0, 3), (1, 2), (1, 3), (2, 4), (3, 4)];

    internal static FrameworkElement Create(DiagramKind kind, string titleKey, bool selected)
    {
        string title = MainWindow.Text(titleKey);
        string note = MainWindow.Text(kind switch
        {
            DiagramKind.Root => "RootGraphNote",
            DiagramKind.Operator => "OperatorNote",
            _ => "ExpansionNote"
        });
        var card = new Border
        {
            Margin = new Thickness(3),
            Padding = new Thickness(9),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = Brush(selected ? "AccentBrush" : "LineBrush"),
            Background = selected ? Brush("SoftAccentBrush") : Brushes.White
        };
        AutomationProperties.SetName(card, title);
        var panel = new StackPanel();
        card.Child = panel;
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        var canvas = new Canvas { Width = Width, Height = Height };
        if (kind == DiagramKind.Expansion)
            DrawExpansion(canvas);
        else
            DrawRoot(canvas, kind == DiagramKind.Operator);
        panel.Children.Add(new Viewbox
        {
            MaxWidth = Width,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 3, 0, 3),
            Child = canvas
        });
        panel.Children.Add(new TextBlock { Text = note, Style = (Style)Application.Current.FindResource("Hint") });
        return card;
    }

    private static void DrawRoot(Canvas canvas, bool changed)
    {
        Point[] points = [new(92, 49), new(92, 139), new(240, 49), new(240, 139), new(395, 94)];
        DrawTemplate(canvas, points, 21);
        PortLink(canvas, points[0], new Point(26, 49), "x₀", input: true, 21);
        PortLink(canvas, points[1], new Point(26, 139), "x₁", input: true, 21);
        PortLink(canvas, points[4], new Point(506, 94), "y", input: false, 21);
        for (int i = 0; i < points.Length; i++)
            DrawNode(canvas, points[i], ((char)('A' + i)).ToString(), 21, i == 4);
        Label(canvas, new Point(320, 63), "① u", 14, Brush("MutedBrush"));
        Label(canvas, new Point(320, 123), "② v", 14, Brush("MutedBrush"));
        if (changed)
            Label(canvas, new Point(396, 52), "+ c·u·v", 20, Brush("AccentBrush"));
    }

    private static void DrawExpansion(Canvas canvas)
    {
        var boundary = new Border
        {
            Width = 265,
            Height = 168,
            BorderBrush = Brush("AccentBrush"),
            BorderThickness = new Thickness(1.5),
            Background = Brush("SoftAccentBrush"),
            CornerRadius = new CornerRadius(12)
        };
        Place(canvas, boundary, 221, 8);
        Label(canvas, new Point(353, 24), MainWindow.Text("ModuleBoundary"), 16, Brush("AccentBrush"));

        Point[] parent = [new(64, 60), new(64, 141), new(150, 60), new(150, 141)];
        Point[] children = [new(260, 60), new(260, 141), new(353, 60), new(353, 141), new(453, 100)];
        foreach (var (from, to) in TemplateEdges[..4])
            Arrow(canvas, parent[from], parent[to], 16, 16, Brush("MutedBrush"));
        DrawTemplate(canvas, children, 20);
        Arrow(canvas, parent[2], children[0], 16, 20, Brush("AccentBrush"));
        Arrow(canvas, parent[3], children[1], 16, 20, Brush("AccentBrush"));
        Label(canvas, new Point(202, 48), "①", 17, Brush("AccentBrush"));
        Label(canvas, new Point(202, 128), "②", 17, Brush("AccentBrush"));
        PortLink(canvas, parent[0], new Point(20, 60), "x₀", input: true, 16);
        PortLink(canvas, parent[1], new Point(20, 141), "x₁", input: true, 16);
        PortLink(canvas, children[4], new Point(521, 100), "y", input: false, 20);
        for (int i = 0; i < parent.Length; i++)
            DrawNode(canvas, parent[i], ((char)('A' + i)).ToString(), 16, false);
        for (int i = 0; i < children.Length; i++)
            DrawNode(canvas, children[i], $"E/{(char)('A' + i)}", 20, true);
    }

    private static void DrawTemplate(Canvas canvas, Point[] points, double radius)
    {
        foreach (var (from, to) in TemplateEdges)
            Arrow(canvas, points[from], points[to], radius, radius, Brush("MutedBrush"));
    }

    private static void PortLink(Canvas canvas, Point node, Point port, string name, bool input, double radius)
    {
        if (input)
            Arrow(canvas, port, node, 11, radius, Brush("MutedBrush"));
        else
            Arrow(canvas, node, port, radius, 11, Brush("MutedBrush"));
        Label(canvas, port, name, 16, Brush("MutedBrush"));
    }

    private static void Arrow(Canvas canvas, Point from, Point to, double fromRadius, double toRadius, Brush stroke)
    {
        Vector direction = to - from;
        direction.Normalize();
        Point start = from + direction * fromRadius;
        Point tip = to - direction * toRadius;
        Point basePoint = tip - direction * 8;
        var side = new Vector(-direction.Y, direction.X) * 4;
        canvas.Children.Add(new Line { X1 = start.X, Y1 = start.Y, X2 = basePoint.X, Y2 = basePoint.Y,
            Stroke = stroke, StrokeThickness = 2 });
        canvas.Children.Add(new Polygon { Points = new PointCollection([tip, basePoint + side, basePoint - side]), Fill = stroke });
    }

    private static void DrawNode(Canvas canvas, Point point, string label, double radius, bool focused)
    {
        var disk = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = focused ? Brush("AccentBrush") : Brushes.White,
            Stroke = focused ? Brush("AccentBrush") : Brush("MutedBrush"),
            StrokeThickness = 2
        };
        Place(canvas, disk, point.X - radius, point.Y - radius);
        Label(canvas, point, label, 17, focused ? Brushes.White : Brush("InkBrush"));
    }

    private static void Label(Canvas canvas, Point center, string text, double size, Brush foreground)
    {
        var label = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = foreground };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Place(canvas, label, center.X - label.DesiredSize.Width / 2, center.Y - label.DesiredSize.Height / 2);
    }

    private static void Place(Canvas canvas, UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        canvas.Children.Add(element);
    }

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
}
