using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MathGraph.FeedbackFractal.Wpf.Model;

namespace MathGraph.FeedbackFractal.Wpf;

/// <summary>Controls the feedback template and its ordered connection inspector.</summary>
public partial class MainWindow : Window
{
    /// <summary>Initializes the complete root template and its controls.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Paths.SelectionChanged += PathChanged;
        Graph.Changed += Update;
        Graph.Selected += path => Paths.SelectedItem = path;
        Update(null);
    }

    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);

    private void Update(string? path)
    {
        var graph = Graph.Model;
        var modules = graph.ExpandedPaths;
        int depth = modules.Count == 0 ? 0 : modules.Max(p => p.Count(c => c == '/'));
        Stats.Text = Format("Stats", graph.Leaves.Count, graph.Edges.Count - 5, modules.Count, depth);
        Paths.ItemsSource = modules.Concat(graph.Leaves).Order(StringComparer.Ordinal).ToArray();
        Paths.SelectedItem = path;
    }

    private void PathChanged(object sender, SelectionChangedEventArgs e)
    {
        var path = Paths.SelectedItem as string;
        Graph.Select(path);
        CollapseButton.IsEnabled = false;
        Selection.Text = Connections.Text = "";
        if (path is null) return;

        var graph = Graph.Model;
        var degree = graph.GetDegree(path);
        var boundary = graph.GetBoundary(path);
        bool module = graph.ExpandedPaths.Contains(path);
        CollapseButton.IsEnabled = module;
        Selection.Text = Format("Selected", path, degree.Incoming, degree.Outgoing);
        if (module)
            Selection.Text += Environment.NewLine + Format("ModuleDirection", FindResource(degree.Incoming == 3 ? "Forward" : "Reverse"));
        var incoming = graph.Edges.ToDictionary(edge => edge.Target);
        var outgoing = graph.Edges.ToDictionary(edge => edge.Source);
        Connections.Text = string.Join(Environment.NewLine,
            boundary.Inputs.Select(p => incoming[p]).Concat(boundary.Outputs.Select(p => outgoing[p])).Select(Describe));
    }

    private string Describe(Edge edge) => Format("Edge", edge.Source.Id, edge.Source.Index + 1, edge.Target.Id, edge.Target.Index + 1);
    private void ResetClick(object sender, RoutedEventArgs e) => Graph.Reset();
    private void CollapseClick(object sender, RoutedEventArgs e)
    {
        if (Paths.SelectedItem is string path) Graph.Collapse(path);
    }
    private void ZoomInClick(object sender, RoutedEventArgs e) => Graph.Zoom(1.3);
    private void ZoomOutClick(object sender, RoutedEventArgs e) => Graph.Zoom(1 / 1.3);
    private void FitClick(object sender, RoutedEventArgs e) => Graph.Fit();
}
