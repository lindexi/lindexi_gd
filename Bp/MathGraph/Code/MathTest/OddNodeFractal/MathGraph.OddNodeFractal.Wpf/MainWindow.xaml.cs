using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using MathGraph.OddNodeFractal.Wpf.Model;

namespace MathGraph.OddNodeFractal.Wpf;

/// <summary>Hosts the odd-node fractal explorer and its graph commands.</summary>
public partial class MainWindow : Window
{
    private const long LargeGraphWarningThreshold = 10_000;
    private const int DeepExpansionWarningThreshold = 128;
    private const int BoundaryVertexCount = 3;
    private readonly GraphView view;
    private OddGraph graph = new(5);

    /// <summary>Creates the explorer with an initial five-node template.</summary>
    public MainWindow()
    {
        InitializeComponent();
        view = new GraphView(graph);
        AutomationProperties.SetName(view, Format("GraphHint"));
        view.ExpandRequested += Expand;
        view.CollapseRequested += Collapse;
        Viewport.Child = view;
        UpdateStats();
    }

    private void CreateClick(object sender, RoutedEventArgs e) => ResetGraph();

    private void NodeCountKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        ResetGraph();
        e.Handled = true;
    }

    private void ResetGraph()
    {
        if (!BigInteger.TryParse(NodeCount.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var count) ||
            count < 3 || count.IsEven)
        {
            RejectNodeCount("InvalidNodeCount");
            return;
        }
        if (count > int.MaxValue)
        {
            RejectNodeCount("NodeCountOutsideModelRange", int.MaxValue);
            return;
        }

        int nodeCount = (int)count;
        if (nodeCount >= LargeGraphWarningThreshold && !Confirm("ConfirmCreateLargeGraph", nodeCount))
            return;

        var next = new OddGraph(nodeCount);
        view.SetGraph(next);
        graph = next;
        UpdateStats();
        ShowStatus("GraphReset", false);
    }

    private void Expand(string path)
    {
        long nextLeafCount = LeafCount + graph.NodeCount - 1;
        int depth = path.AsSpan().Count('/');
        if (depth >= DeepExpansionWarningThreshold)
        {
            if (!Confirm("ConfirmDeepExpansion", nextLeafCount, depth))
                return;
        }
        else if (nextLeafCount >= LargeGraphWarningThreshold && !Confirm("ConfirmExpandLargeGraph", nextLeafCount))
        {
            return;
        }

        graph.Expand(path);
        view.SetGraph(graph, path);
        UpdateStats();
        ShowStatus("Expanded", false, path);
    }

    private void Collapse(string path)
    {
        graph.Collapse(path);
        view.SetGraph(graph, path);
        UpdateStats();
        ShowStatus("Collapsed", false, path);
    }

    private long LeafCount => (long)graph.Vertices.Count - BoundaryVertexCount;

    private bool Confirm(string key, params object[] args) =>
        MessageBox.Show(this, Format(key, args), Format("Title"), MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void RejectNodeCount(string key, params object[] args)
    {
        ShowStatus(key, true, args);
        NodeCount.Focus();
        NodeCount.SelectAll();
    }

    private void UpdateStats() =>
        Stats.Text = Format("GraphStats", graph.NodeCount, LeafCount, graph.Edges.Count, graph.ExpandedPaths.Count);

    private void ShowStatus(string key, bool isError, params object[] args)
    {
        Status.Foreground = isError ? Brushes.DarkRed : Foreground;
        Status.Text = Format(key, args);
    }

    private string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);

    private void ZoomInClick(object sender, RoutedEventArgs e) => view.Zoom(1.25);
    private void ZoomOutClick(object sender, RoutedEventArgs e) => view.Zoom(1 / 1.25);
    private void FitClick(object sender, RoutedEventArgs e) => view.Fit();
}
