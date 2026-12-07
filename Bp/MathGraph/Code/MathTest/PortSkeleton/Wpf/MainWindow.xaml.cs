using System.Globalization;
using System.Windows;
using MathGraph.PortSkeleton.Lib;

namespace MathGraph.PortSkeleton.Wpf;

/// <summary>Hosts the graph and its controls.</summary>
public partial class MainWindow : Window
{
    private readonly GraphView graph = new();

    /// <summary>Opens the experiment at the default three-input root.</summary>
    public MainWindow()
    {
        InitializeComponent();
        GraphHost.Content = graph;
        graph.Edited += UpdateStats;
        graph.Hovered += UpdateLocation;
        graph.BudgetExceeded += () => Status.Text = Format("Budget", PortGraph.MaxReplacements);
        UpdateStats();
    }

    internal static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Resource(key), args);

    private static string Resource(string key) => (string)Application.Current.FindResource(key);

    private void ResetClick(object sender, RoutedEventArgs e) => graph.Reset(new(Signature.SelectedIndex + 1));

    private void FitClick(object sender, RoutedEventArgs e) => graph.Fit();

    private void UpdateStats()
    {
        var model = graph.Model;
        int external = model.Vertices.Values.Count(vertex => vertex.IsExternal);
        Stats.Text = Format("Stats", model.Vertices.Count - external, external, model.Edges.Count, model.Modules.Count - 1);
        Status.Text = string.Empty;
    }

    private void UpdateLocation(string? path)
    {
        var model = graph.Model;
        if (path is not null && model.Vertices.TryGetValue(path, out var vertex))
            Location.Text = Format("VertexLocation", path, Resource(vertex.Role.ToString()), vertex.Degree.Incoming, vertex.Degree.Outgoing);
        else if (path is not null && model.Modules.TryGetValue(path, out var module))
            Location.Text = Format("ModuleLocation", path, module.Signature.Incoming, module.Signature.Outgoing);
        else
            Location.Text = string.Empty;
    }
}
