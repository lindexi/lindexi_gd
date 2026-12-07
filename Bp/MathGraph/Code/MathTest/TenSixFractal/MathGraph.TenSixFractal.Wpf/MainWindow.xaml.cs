using System.Windows;

namespace MathGraph.TenSixFractal;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        View.Changed += UpdateStatus;
        UpdateStatus();
    }
    private void UpdateStatus()
    {
        Stats.Text = $"真实点 {View.Graph.Leaves.Count()}　有向边 {View.Graph.Wires.Count}　已展开 {View.Graph.Modules.Count()}";
        Details.Text = View.Description;
    }
    private void FitClick(object sender, RoutedEventArgs e) => View.ShowRoot();
    private void CollapseClick(object sender, RoutedEventArgs e) => View.CloseCurrent();
    private void ResetClick(object sender, RoutedEventArgs e) => View.Reset();
}
