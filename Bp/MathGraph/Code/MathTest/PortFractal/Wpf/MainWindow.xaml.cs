using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MathGraph.PortFractal.Lib;

namespace MathGraph.PortFractal.Wpf;

public partial class MainWindow : Window
{
    private static readonly GraphBudget DisplayBudget = new(150, 700);
    private int depth;

    /// <summary>Opens the experiment on the basic candidate graph.</summary>
    public MainWindow()
    {
        InitializeComponent();
        Legend.Text = Text("Legend", FractalGenerator.InputCount, FractalGenerator.OutputCount);
        Mode.SelectedIndex = 0;
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e) => ShowDepth(depth);

    private void Expand(object sender, RoutedEventArgs e) => ShowDepth(depth + 1);

    private void Reset(object sender, RoutedEventArgs e) => ShowDepth(0);

    private void ShowDepth(int requestedDepth)
    {
        var mode = Mode.SelectedIndex == 1 ? OutputMode.StrictOneToOne : OutputMode.CollectByIndex;
        ExpandButton.IsEnabled = mode == OutputMode.CollectByIndex;
        if (FractalGenerator.TryGenerate(requestedDepth, mode, out var graph, out var diagnostic, DisplayBudget))
        {
            depth = graph.Depth;
            Graph.SetGraph(graph);
            int leafCount = graph.Vertices.Count(vertex => vertex.Kind == VertexKind.Leaf);
            Stats.Text = Text("Stats", depth, leafCount, graph.Vertices.Count - leafCount, graph.Edges.Count);
            Status.Text = string.Empty;
            return;
        }

        switch (diagnostic)
        {
            case StrictOutputMismatch strict:
                depth = requestedDepth;
                Graph.SetGraph(null);
                Stats.Text = string.Empty;
                Status.Text = Text("StrictFailure", depth, strict.RequiredOutputs, strict.AvailableOutputs);
                break;
            case BudgetExceeded exceeded:
                Status.Text = Text("BudgetFailure", exceeded.Depth, exceeded.RequiredLeaves, exceeded.RequiredEdges,
                    exceeded.Budget.MaxLeaves, exceeded.Budget.MaxEdges);
                break;
        }
    }

    private string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, (string)FindResource(key), args);
}
