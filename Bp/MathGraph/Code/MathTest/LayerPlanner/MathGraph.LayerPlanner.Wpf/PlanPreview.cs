using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MathGraph.LayerPlanner.Wpf;

internal sealed class PlanPreview
{
    private const int MaxPreviewNodes = 320;
    private const int MaxPreviewEdges = 960;
    private const int MaxWiringRows = 2000;
    private const double ColumnGap = 178;
    private const double RowGap = 52;
    private const double NodeWidth = 102;
    private const double NodeHeight = 34;
    private const double Left = 18;
    private const double Top = 54;

    private readonly IReadOnlyList<LayerNode>[] layers;
    private readonly int[] layerSizes;
    private readonly PortConnection[] graphEdges;

    private PlanPreview(IReadOnlyList<LayerNode>[] layers, int[] layerSizes, PortConnection[] graphEdges,
        int totalConnections, WiringRow[] wiring)
    {
        this.layers = layers;
        this.layerSizes = layerSizes;
        this.graphEdges = graphEdges;
        TotalConnections = totalConnections;
        Wiring = wiring;
    }

    internal int TotalConnections { get; }
    internal IReadOnlyList<WiringRow> Wiring { get; }

    internal string GraphDescription => Texts.Get("GraphSummary", layers.Sum(layer => layer.Count), layerSizes.Sum(),
        graphEdges.Length, TotalConnections) + (layers.Sum(layer => layer.Count) < layerSizes.Sum() || graphEdges.Length < TotalConnections
            ? Texts.Get("GraphLimited") : string.Empty);

    internal string WiringDescription => Texts.Get(Wiring.Count < TotalConnections ? "WiringLimited" : "WiringSummary",
        Wiring.Count, TotalConnections);

    internal static PlanPreview Create(LayerPlan plan, CancellationToken cancellationToken)
    {
        IReadOnlyList<LayerNode>[] fullLayers = [plan.InputBoundary, ..plan.Layers, plan.OutputBoundary];
        var layerSizes = fullLayers.Select(layer => layer.Count).ToArray();
        var maxNodesPerLayer = Math.Min(18, MaxPreviewNodes / fullLayers.Length);
        var maxEdgesPerCut = MaxPreviewEdges / (fullLayers.Length - 1);
        IReadOnlyList<LayerNode>[] visibleLayers = fullLayers.Select(layer => (IReadOnlyList<LayerNode>)layer.Take(maxNodesPerLayer).ToArray()).ToArray();
        var visibleNodes = visibleLayers.SelectMany(layer => layer).Select(node => node.Address).ToHashSet();
        var edgesPerCut = new int[fullLayers.Length - 1];
        List<PortConnection> visibleEdges = [];
        var rows = new WiringRow[Math.Min(MaxWiringRows, plan.Connections.Count)];

        for (var i = 0; i < plan.Connections.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var edge = plan.Connections[i];
            if (i < rows.Length)
                rows[i] = new(i + 1, FormatEndpoint(edge.Source), FormatEndpoint(edge.Target));

            var cut = edge.Source.Node.LayerIndex;
            if (edgesPerCut[cut] < maxEdgesPerCut && visibleNodes.Contains(edge.Source.Node) && visibleNodes.Contains(edge.Target.Node))
            {
                visibleEdges.Add(edge);
                edgesPerCut[cut]++;
            }
        }

        return new(visibleLayers, layerSizes, visibleEdges.ToArray(), plan.Connections.Count, rows);
    }

    internal void Draw(Canvas canvas)
    {
        var maxRows = layers.Max(layer => layer.Count);
        canvas.Width = Left * 2 + (layers.Length - 1) * ColumnGap + NodeWidth;
        canvas.Height = Top + maxRows * RowGap + 14;
        var positions = new Dictionary<NodeAddress, LayerNodePosition>();
        for (var column = 0; column < layers.Length; column++)
        {
            var x = Left + column * ColumnGap;
            var isBoundary = column == 0 || column == layers.Length - 1;
            var heading = Texts.Get(column == 0 ? "InputLayer" : isBoundary ? "OutputLayer" : "RealLayer", column);
            var count = Texts.Get("LayerNodeCount", layers[column].Count, layerSizes[column]);
            Add(canvas, new TextBlock { Text = $"{heading}\n{count}", FontWeight = FontWeights.SemiBold }, x, 8);

            var y = Top + (maxRows - layers[column].Count) * RowGap / 2;
            foreach (var node in layers[column])
            {
                var fill = isBoundary ? Brushes.LightBlue : Brushes.Honeydew;
                var box = new Border
                {
                    Width = NodeWidth, Height = NodeHeight, Background = fill, BorderBrush = Brushes.SlateGray,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                    Child = new TextBlock
                    {
                        Text = Texts.Get("NodeLabel", node.Address.NodeIndex, node.InputDegree, node.OutputDegree),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Panel.SetZIndex(box, 1);
                Add(canvas, box, x, y);
                positions.Add(node.Address, new(node, x, y));
                y += RowGap;
            }
        }

        foreach (var edge in graphEdges)
        {
            var source = positions[edge.Source.Node];
            var target = positions[edge.Target.Node];
            var start = Port(source, edge.Source.PortIndex, output: true);
            var end = Port(target, edge.Target.PortIndex, output: false);
            var middle = (start.X + end.X) / 2;
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(start, isFilled: false, isClosed: false);
                context.BezierTo(new(middle, start.Y), new(middle, end.Y), end, isStroked: true, isSmoothJoin: false);
            }
            geometry.Freeze();
            canvas.Children.Add(new Path
            {
                Data = geometry, Stroke = Brushes.SteelBlue, StrokeThickness = 1.3, Opacity = 0.72,
                ToolTip = $"{FormatEndpoint(edge.Source)} → {FormatEndpoint(edge.Target)}"
            });
        }
    }

    private static Point Port(LayerNodePosition position, int index, bool output)
    {
        var degree = output ? position.Node.OutputDegree : position.Node.InputDegree;
        return new(position.X + (output ? NodeWidth : 0), position.Y + NodeHeight * (index + 1) / (degree + 1d));
    }

    private static void Add(Canvas canvas, UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        canvas.Children.Add(element);
    }

    private static string FormatEndpoint(PortEndpoint endpoint) => $"{endpoint.Node.LayerIndex} / {endpoint.Node.NodeIndex} / {endpoint.PortIndex}";

    internal sealed record WiringRow(int Number, string Source, string Target);
    private readonly record struct LayerNodePosition(LayerNode Node, double X, double Y);
}