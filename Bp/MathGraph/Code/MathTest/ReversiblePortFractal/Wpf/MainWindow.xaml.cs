using System.Globalization;
using System.Windows;
using MathGraph.ReversiblePortFractal.Lib;

namespace MathGraph.ReversiblePortFractal.Wpf;

/// <summary>Hosts the configurable graph and its interaction controls.</summary>
public partial class MainWindow : Window
{
    /// <summary>Initializes the default five-point graph.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Graph.Edited += UpdateStats;
        Graph.BudgetExceeded += ShowBudgetError;
        Graph.Hovered += ShowLocation;
        UpdateStats();
    }

    private string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);

    private void GenerateClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(InputCount.Text, out int n) || n < 2 ||
            !int.TryParse(LayerCount.Text, out int layers) || layers < 3 || layers % 2 == 0)
        {
            Status.Text = (string)FindResource("InvalidDimensions");
            return;
        }

        try
        {
            Graph.Reset(new(n, layers));
        }
        catch (GraphBudgetException)
        {
            ShowBudgetError();
        }
    }

    private void FitClick(object sender, RoutedEventArgs e) => Graph.Fit();

    private void ShowBudgetError() => Status.Text = Format("ResourceBudget", ReversibleGraph.MaxEdges, ReversibleGraph.MaxAddressCharacters);

    private void UpdateStats()
    {
        var graph = Graph.Model;
        int external = graph.Vertices.Values.Count(vertex => vertex.IsExternal);
        Stats.Text = Format("Stats", graph.Vertices.Count - external, external, graph.Edges.Count, graph.Modules.Count - 1);
        Status.Text = string.Empty;
    }

    private void ShowLocation(string? path)
    {
        if (path is not null && Graph.Model.Vertices.TryGetValue(path, out var vertex))
            Location.Text = Format("LeafLocation", path, vertex.Degree.Incoming, vertex.Degree.Outgoing);
        else if (path is not null && Graph.Model.Modules.TryGetValue(path, out var module))
            Location.Text = Format("ModuleLocation", path, FindResource(module.Direction == Direction.Forward ? "Forward" : "Reverse"));
        else
            Location.Text = string.Empty;
    }
}
