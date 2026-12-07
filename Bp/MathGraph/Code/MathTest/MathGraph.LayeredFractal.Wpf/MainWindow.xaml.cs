using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using MathGraph.LayeredFractal.Wpf.Model;

namespace MathGraph.LayeredFractal.Wpf;

/// <summary>Hosts the layered fractal explorer and its graph commands.</summary>
public partial class MainWindow : Window
{
    private readonly GraphView view;
    private LayeredGraph graph = new();

    /// <summary>Creates the explorer with the fixed eleven-point template.</summary>
    public MainWindow()
    {
        InitializeComponent();
        view = new GraphView();
        AutomationProperties.SetName(view, GraphView.Text("Subtitle"));
        AutomationProperties.SetHelpText(view, GraphView.Text("Controls"));
        view.ExpandRequested += Expand;
        view.CollapseRequested += Collapse;
        view.ViewChanged += UpdateStats;
        Viewport.Child = view;
        ShowInitialGraph();
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        graph = new LayeredGraph();
        ShowInitialGraph();
    }

    private void ZoomOutClick(object sender, RoutedEventArgs e) => view.Zoom(1 / 1.2);

    private void ZoomInClick(object sender, RoutedEventArgs e) => view.Zoom(1.2);

    private void FitClick(object sender, RoutedEventArgs e) => view.Fit();

    private void ShowInitialGraph()
    {
        view.ShowGraph(graph);
        UpdateStats();
        Status.Text = GraphView.Text("InitialStatus");
    }

    private void Expand(string path)
    {
        var degree = graph.GetDegree(path);
        if (degree is not ({ Incoming: 1, Outgoing: 2 } or { Incoming: 2, Outgoing: 1 }))
        {
            Status.Text = Format("NotExpandable", DisplayPath(path));
            return;
        }

        var direction = graph.GetDirection(path);
        graph.Expand(path);
        view.ShowGraph(graph, path);
        Status.Text = Format("ExpandStatus", DisplayPath(path), GraphView.OrientationText(direction));
    }

    private void Collapse(string path)
    {
        graph.Collapse(path);
        view.ShowGraph(graph, path);
        Status.Text = Format("CollapseStatus", DisplayPath(path));
    }

    private void UpdateStats()
    {
        int boundaryCount = graph.Vertices.Count(vertex => vertex.IsBoundary);
        Stats.Text = Format("StatsFormat", graph.Vertices.Count - boundaryCount, boundaryCount,
            graph.Edges.Count, graph.ExpandedPaths.Count, view.Scale);
    }

    private static string DisplayPath(string path) => path[(path.IndexOf('/') + 1)..];

    private static string Format(string key, params object[] values) =>
        string.Format(CultureInfo.CurrentCulture, GraphView.Text(key), values);
}
