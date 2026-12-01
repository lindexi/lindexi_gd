using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace MathGraph.ActionDuelReplay;

internal static class ReplaySelfTest
{
    internal static async Task RunAsync(string dataDirectory)
    {
        Require(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA &&
                Application.Current.Dispatcher.CheckAccess(), "WPF self-test requires the STA application dispatcher.");
        ReplayDataChecks.Verify(await ReplayData.LoadAsync(dataDirectory, CancellationToken.None));
        var window = CreateHiddenWindow(dataDirectory);
        try
        {
            await window.LoadArchiveAsync();
            Require(window.StatusPanel.Visibility == Visibility.Collapsed && window.ReplayContent.Visibility == Visibility.Visible &&
                    window.ReplayControls.IsEnabled, "The real archives did not load into the replay controls.");
            ReplayDataChecks.Verify(window.Rows);
            Require(window.TaskPicker.Items.Count == 2 && Equals(window.TaskPicker.SelectedItem, "ridge") &&
                    Equals(window.CheckpointPicker.SelectedItem, 64) && window.CheckpointPicker.Items.Count == 2 &&
                    window.SeedPicker.Items.Count == 16, "The startup archive selectors are incorrect.");
            Require(window.WarmupButton.IsChecked == true && !window.PreviousButton.IsEnabled && window.NextButton.IsEnabled &&
                    window.GraphPanel.Children.Count == 1 && window.GatePanel.Visibility == Visibility.Collapsed &&
                    window.PilotPanel.Visibility == Visibility.Collapsed && window.ResultsPanel.Visibility == Visibility.Collapsed,
                "Warmup leaked later-stage data or did not show the root graph.");
            VerifyGraph(window.GraphPanel.Children[0], expectedNodes: 5, expectedLinks: 9);

            Click(window.NextButton);
            Require(window.HandoffButton.IsChecked == true && window.GraphPanel.Children.Count == 2 &&
                    window.GatePanel.Visibility == Visibility.Visible &&
                    window.GateStatus.Text.Contains(0.10.ToString("0.00", CultureInfo.CurrentCulture), StringComparison.Ordinal),
                "Next did not display the handoff graph pair and RMSE threshold.");
            VerifyGraph(window.GraphPanel.Children[1], expectedNodes: 9, expectedLinks: 15);
            Click(window.PreviousButton);
            Require(window.WarmupButton.IsChecked == true && window.GatePanel.Visibility == Visibility.Collapsed,
                "Previous did not return to warmup.");

            var forced = window.Rows.First(row => row.Task == "interaction" && row.Checkpoint == 256 && !row.Passed);
            Choose(window, forced);
            Require(window.WarmupButton.IsChecked == true && window.StageDetail.Text.Contains("256", StringComparison.Ordinal),
                "Changing task, checkpoint and seed did not refresh the warmup record.");
            Click(window.PilotButton);
            Require(window.PilotButton.IsChecked == true && window.PilotPanel.Visibility == Visibility.Visible &&
                    window.ExpansionScore.Text.Contains(MainWindow.Text("NotRun"), StringComparison.Ordinal) &&
                    window.OperatorScore.Text.Contains(MainWindow.Text("NotRun"), StringComparison.Ordinal) &&
                    window.BudgetBar.Value == forced.HandoffCost && window.GraphPanel.Children.Count == 1,
                "Failed handoff must show both pilots as not run and only charge handoff.");
            Click(window.SelectionButton);
            Require(window.SelectionButton.IsChecked == true && window.StageDetail.Text == MainWindow.Text("ForcedOperator") &&
                    GraphCaption(window) == MainWindow.Text("SelectedOperatorGraph"), "The forced operator decision was not shown.");

            var comparedOperator = window.Rows.First(row => row.Task == "interaction" && row.Checkpoint == 64 && row.Passed && !row.Expanded);
            Choose(window, comparedOperator);
            Click(window.PilotButton);
            VerifyComparedPilots(window, comparedOperator);
            Click(window.SelectionButton);
            Require(window.StageDetail.Text == MainWindow.Text("SelectedOperator") &&
                    GraphCaption(window) == MainWindow.Text("SelectedOperatorGraph"), "The compared operator decision was not shown.");

            var expanded = window.Rows.First(row => row.Task == "ridge" && row.Checkpoint == 256 && row.Expanded);
            Choose(window, expanded);
            Click(window.PilotButton);
            VerifyComparedPilots(window, expanded);
            Click(window.SelectionButton);
            Require(window.StageDetail.Text == MainWindow.Text("SelectedExpansion") &&
                    GraphCaption(window) == MainWindow.Text("SelectedExpansionGraph"), "The selected five-point replacement was not shown.");
            Click(window.NextButton);
            Require(window.OutcomeButton.IsChecked == true && !window.NextButton.IsEnabled &&
                    window.ResultsPanel.Visibility == Visibility.Visible && window.ResultsGrid.Children.Count == 25 &&
                    GraphCaption(window) == MainWindow.Text("WinnerExpansion") && window.BudgetBar.Maximum == expanded.Budget && window.BudgetBar.Value == expanded.Duel.Cost,
                "The final phase did not display all four arms and actual duel spend.");
            Require(ContainsText(window.CostGrid, (expanded.Budget - expanded.Duel.Cost).ToString("N0", CultureInfo.CurrentCulture)) &&
                    ContainsText(window.ResultsGrid, expanded.Duel.TestMse.ToString("F6", CultureInfo.CurrentCulture)) &&
                    window.ValidationGap.Text.Contains("G = D − O", StringComparison.Ordinal) &&
                    window.TestGap.Text.Contains("G = D − O", StringComparison.Ordinal), "The final budget remainder, test loss or gap is missing.");

            Choose(window, forced);
            Require(ContainsText(window.ResultsGrid, MainWindow.Text("FallbackArm")) &&
                    GraphCaption(window) == MainWindow.Text("WinnerOperator"), "The final phase did not show paid fallback and the forced deployment.");

            var negative = window.Rows.First(row => row.Duel.TestMse < (row.Expanded ? row.Expansion : row.Operator).TestMse);
            Choose(window, negative);
            Require(window.OutcomeButton.IsChecked == true && window.TestGap.Text.Contains("K = D − P = -", StringComparison.Ordinal),
                "Switching seed at outcome did not preserve the phase or show negative K.");
        }
        finally
        {
            window.Close();
        }

        var missing = CreateHiddenWindow(Path.Combine(dataDirectory, Guid.NewGuid().ToString("N")));
        try
        {
            await missing.LoadArchiveAsync();
            Require(missing.StatusPanel.Visibility == Visibility.Visible && missing.RetryButton.Visibility == Visibility.Visible &&
                    missing.RetryButton.IsEnabled && missing.StatusTitle.Text == MainWindow.Text("LoadError") &&
                    missing.StatusDetail.Text.Length > 0 && !missing.ReplayControls.IsEnabled &&
                    missing.ReplayContent.Visibility == Visibility.Collapsed,
                "Missing data did not display the Chinese error and retry button.");
        }
        finally
        {
            missing.Close();
        }
    }

    private static MainWindow CreateHiddenWindow(string dataDirectory)
    {
        var window = new MainWindow(dataDirectory);
        Require(new WindowInteropHelper(window).EnsureHandle() != IntPtr.Zero && !window.IsVisible,
            "The WPF test window could not be created without showing it.");
        if (window.Content is UIElement content)
        {
            content.Measure(new Size(window.Width, window.Height));
            content.Arrange(new Rect(0, 0, window.Width, window.Height));
            content.UpdateLayout();
        }
        return window;
    }

    private static void Choose(MainWindow window, ReplayRow row)
    {
        window.TaskPicker.SelectedItem = row.Task;
        window.CheckpointPicker.SelectedItem = row.Checkpoint;
        window.SeedPicker.SelectedItem = row.Seed;
        Require(Equals(window.TaskPicker.SelectedItem, row.Task) && Equals(window.CheckpointPicker.SelectedItem, row.Checkpoint) &&
                Equals(window.SeedPicker.SelectedItem, row.Seed), "The requested task/checkpoint/seed were not selected.");
    }

    private static void VerifyComparedPilots(MainWindow window, ReplayRow row)
    {
        Require(window.PilotButton.IsChecked == true && window.GraphPanel.Children.Count == 2 &&
                window.ExpansionScore.Text == MainWindow.Format("PilotLine", MainWindow.Text("Expansion"),
                    row.ExpansionPilotMse?.ToString("G", CultureInfo.CurrentCulture) ?? string.Empty, row.ExpansionPilotUpdates) &&
                window.OperatorScore.Text == MainWindow.Format("PilotLine", MainWindow.Text("Operator"),
                    row.OperatorPilotMse?.ToString("G", CultureInfo.CurrentCulture) ?? string.Empty, row.OperatorPilotUpdates) &&
                window.BudgetBar.Value == row.HandoffCost + row.PilotTrainingCost + row.EvaluationCost &&
                window.CostsDetail.Text == MainWindow.Text("CostsBoth") && window.ResultsPanel.Visibility == Visibility.Collapsed,
            "The two pilot scores or fees were not populated, or held-out results appeared too early.");
    }

    private static void VerifyGraph(UIElement graph, int expectedNodes, int expectedLinks)
    {
        Require(graph is Border { Child: StackPanel { Children: [_, Viewbox { Child: Canvas canvas }, _] } } &&
                canvas.Children.OfType<System.Windows.Shapes.Ellipse>().Count() == expectedNodes &&
                canvas.Children.OfType<System.Windows.Shapes.Line>().Count() == expectedLinks,
            $"Expected a graph with {expectedNodes} nodes and {expectedLinks} links including the boundary.");
    }

    private static bool ContainsText(Grid grid, string value) => grid.Children.Cast<FrameworkElement>().Any(child => child switch
    {
        Border { Child: TextBlock label } => label.Text == value,
        StackPanel panel => panel.Children.OfType<TextBlock>().Any(label => label.Text == value),
        _ => false
    });

    private static string GraphCaption(MainWindow window) => AutomationProperties.GetName(window.GraphPanel.Children[0]);

    private static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
