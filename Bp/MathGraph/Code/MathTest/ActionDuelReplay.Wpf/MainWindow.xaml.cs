using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace MathGraph.ActionDuelReplay;

internal partial class MainWindow : Window
{
    private const double PortThreshold = 0.10;
    private readonly string _dataDirectory;
    private readonly RadioButton[] _stageButtons;
    private IReadOnlyList<ReplayRow> _rows = [];
    private CancellationTokenSource? _loadCancellation;
    private bool _updatingPickers;
    private ReplayRow? _row;
    private Stage _stage;

    private enum Stage { Warmup, Handoff, Pilot, Selection, Outcome }

    internal MainWindow(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
        InitializeComponent();
        _stageButtons = [WarmupButton, HandoffButton, PilotButton, SelectionButton, OutcomeButton];
        Closed += (_, _) => _loadCancellation?.Cancel();
    }

    internal IReadOnlyList<ReplayRow> Rows => _rows;

    internal async Task LoadArchiveAsync()
    {
        if (_loadCancellation is not null)
            return;

        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        ShowStatus(Text("Loading"));
        try
        {
            var rows = await Task.Run(() => ReplayData.LoadAsync(_dataDirectory, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (rows.Count == 0)
                throw new InvalidDataException("The archive contains no replay rows.");

            _rows = rows;
            SetPickers(() =>
            {
                TaskPicker.ItemsSource = _rows.Select(row => row.Task).Distinct().OrderDescending(StringComparer.Ordinal).ToArray();
                TaskPicker.SelectedIndex = 0;
                PopulateCheckpoints();
            });
            SelectRow();
            ReplayControls.IsEnabled = true;
            ReplayContent.Visibility = Visibility.Visible;
            StatusPanel.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Closing the window ends the read; there is no error to display.
        }
        catch (IOException ex) when (!cancellation.IsCancellationRequested)
        {
            ShowLoadError(ex, ex is FileNotFoundException or DirectoryNotFoundException ? "LoadErrorMissing" : "LoadErrorRead");
        }
        catch (UnauthorizedAccessException ex) when (!cancellation.IsCancellationRequested)
        {
            ShowLoadError(ex, "LoadErrorAccess");
        }
        catch (InvalidDataException ex) when (!cancellation.IsCancellationRequested)
        {
            ShowLoadError(ex, "LoadErrorInvalid");
        }
        catch (JsonException ex) when (!cancellation.IsCancellationRequested)
        {
            ShowLoadError(ex, "LoadErrorInvalid");
        }
        finally
        {
            _loadCancellation = null;
        }
    }

    private void ShowStatus(string title, string? detail = null)
    {
        ReplayControls.IsEnabled = false;
        ReplayContent.Visibility = Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Visible;
        StatusTitle.Text = title;
        StatusDetail.Text = detail ?? string.Empty;
        StatusDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowLoadError(Exception exception, string reason)
    {
        Trace.TraceWarning("{0}", exception);
        ShowStatus(Text("LoadError"), Text(reason) + Environment.NewLine + Format("LoadErrorPath", _dataDirectory));
    }

    private async void RetryClicked(object sender, RoutedEventArgs e) => await LoadArchiveAsync();

    private void TaskChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPickers)
            return;

        SetPickers(PopulateCheckpoints);
        SelectRow();
    }

    private void CheckpointChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingPickers)
            return;

        SetPickers(PopulateSeeds);
        SelectRow();
    }

    private void SeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingPickers)
            SelectRow();
    }

    private void SetPickers(Action update)
    {
        _updatingPickers = true;
        try
        {
            update();
        }
        finally
        {
            _updatingPickers = false;
        }
    }

    private void PopulateCheckpoints()
    {
        var prior = CheckpointPicker.SelectedItem;
        CheckpointPicker.ItemsSource = _rows.Where(row => row.Task == (string?)TaskPicker.SelectedItem)
            .Select(row => row.Checkpoint).Distinct().Order().ToArray();
        RestoreSelection(CheckpointPicker, prior);
        PopulateSeeds();
    }

    private void PopulateSeeds()
    {
        var prior = SeedPicker.SelectedItem;
        SeedPicker.ItemsSource = _rows.Where(row => row.Task == (string?)TaskPicker.SelectedItem &&
                                                   row.Checkpoint == (int?)CheckpointPicker.SelectedItem)
            .Select(row => row.Seed).Distinct().Order().ToArray();
        RestoreSelection(SeedPicker, prior);
    }

    private static void RestoreSelection(ComboBox picker, object? prior)
    {
        if (prior is not null && picker.Items.Contains(prior))
            picker.SelectedItem = prior;
        else
            picker.SelectedIndex = 0;
    }

    private void SelectRow()
    {
        if (TaskPicker.SelectedItem is not string task || CheckpointPicker.SelectedItem is not int checkpoint ||
            SeedPicker.SelectedItem is not int seed)
            return;

        _row = _rows.Single(row => row.Task == task && row.Checkpoint == checkpoint && row.Seed == seed);
        SetStage(_stage);
    }

    private void PreviousClicked(object sender, RoutedEventArgs e) => SetStage((Stage)Math.Max(0, (int)_stage - 1));

    private void NextClicked(object sender, RoutedEventArgs e) => SetStage((Stage)Math.Min((int)Stage.Outcome, (int)_stage + 1));

    private void StageClicked(object sender, RoutedEventArgs e) => SetStage((Stage)Array.IndexOf(_stageButtons, sender));

    private void SetStage(Stage stage)
    {
        if (_row is not { } row)
            return;

        _stage = stage;
        _stageButtons[(int)stage].IsChecked = true;
        PreviousButton.IsEnabled = stage != Stage.Warmup;
        NextButton.IsEnabled = stage != Stage.Outcome;
        StageHeading.Text = Text(stage switch
        {
            Stage.Warmup => "WarmupStage",
            Stage.Handoff => "HandoffStage",
            Stage.Pilot => "PilotStage",
            Stage.Selection => "SelectionStage",
            _ => "OutcomeStage"
        });
        StageDetail.Text = stage switch
        {
            Stage.Warmup => Format("WarmupDetail", row.Checkpoint),
            Stage.Handoff => Text("HandoffDetail"),
            Stage.Pilot => Text(row.Passed ? "PilotDetail" : "PilotSkipped"),
            Stage.Selection => Text(DecisionKey(row)),
            _ => Format(row.Passed ? "OutcomeFromPilot" : "OutcomeForced", row.FollowupUpdates)
        };

        GatePanel.Visibility = VisibilityFor(stage >= Stage.Handoff);
        GateStatus.Text = stage >= Stage.Handoff
            ? Format("GateLine", Score(row.PortRmse), PortThreshold.ToString("0.00", CultureInfo.CurrentCulture),
                Text(row.Passed ? "Passed" : "Failed"))
            : string.Empty;
        PilotPanel.Visibility = VisibilityFor(stage >= Stage.Pilot);
        ExpansionScore.Text = stage >= Stage.Pilot ? PilotScore("Expansion", row.ExpansionPilotMse, row.ExpansionPilotUpdates) : string.Empty;
        OperatorScore.Text = stage >= Stage.Pilot ? PilotScore("Operator", row.OperatorPilotMse, row.OperatorPilotUpdates) : string.Empty;

        RenderGraphs(row);
        RenderBudget(row);
        ResultsPanel.Visibility = VisibilityFor(stage == Stage.Outcome);
        if (stage == Stage.Outcome)
            RenderResults(row);
        else
        {
            ResultsGrid.Children.Clear();
            ValidationGap.Text = TestGap.Text = string.Empty;
        }
        BodyScroll.ScrollToTop();
    }

    private static string DecisionKey(ReplayRow row) => !row.Passed ? "ForcedOperator" : row.Expanded ? "SelectedExpansion"
        : row.ExpansionPilotMse == row.OperatorPilotMse ? "SelectedTie" : "SelectedOperator";

    private static string PilotScore(string title, double? mse, int updates) => mse is double value
        ? Format("PilotLine", Text(title), Score(value), updates)
        : Format("PilotNotRunLine", Text(title));

    private void GraphPanelResized(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            UpdateGraphColumns(e.NewSize.Width);
    }

    private void UpdateGraphColumns(double width) => GraphPanel.Columns = width >= 760 ? Math.Max(1, GraphPanel.Children.Count) : 1;

    private void RenderGraphs(ReplayRow row)
    {
        GraphPanel.Children.Clear();
        if (_stage == Stage.Warmup)
        {
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Root, "RootGraph", false));
        }
        else if (_stage == Stage.Handoff)
        {
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Root, "RootGraph", false));
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Expansion, "ExpansionAttempt", false));
        }
        else if (_stage == Stage.Pilot && row.Passed)
        {
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Expansion, "Expansion", false));
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Operator, "Operator", false));
        }
        else if (_stage == Stage.Pilot)
        {
            GraphPanel.Children.Add(ReplayDiagram.Create(DiagramKind.Root, "RootGraph", false));
        }
        else
        {
            bool deployed = _stage == Stage.Outcome;
            GraphPanel.Children.Add(row.Expanded
                ? ReplayDiagram.Create(DiagramKind.Expansion, deployed ? "WinnerExpansion" : "SelectedExpansionGraph", true)
                : ReplayDiagram.Create(DiagramKind.Operator, deployed ? "WinnerOperator" : "SelectedOperatorGraph", true));
        }
        UpdateGraphColumns(GraphPanel.ActualWidth);
    }

    private void RenderBudget(ReplayRow row)
    {
        bool showHandoff = _stage >= Stage.Handoff;
        bool showPilot = _stage >= Stage.Pilot;
        bool showFollowup = _stage == Stage.Outcome;
        long used = (showHandoff ? row.HandoffCost : 0) + (showPilot ? row.PilotTrainingCost + row.EvaluationCost : 0) +
                    (showFollowup ? row.FollowupCost : 0);
        BudgetBar.Maximum = row.Budget;
        BudgetBar.Value = used;
        CostsDetail.Text = showPilot ? Text(row.Passed ? "CostsBoth" : "CostsSkipped") : string.Empty;
        CostsDetail.Visibility = VisibilityFor(showPilot);
        PrepareGrid(CostGrid, 3, 2);
        AddCost(0, 0, "Budget", Units(row.Budget));
        AddCost(0, 1, "HandoffCost", CostValue(row.HandoffCost, showHandoff));
        AddCost(0, 2, "PilotCost", CostValue(row.PilotTrainingCost, showPilot, row.Passed));
        AddCost(1, 0, "EvaluationCost", CostValue(row.EvaluationCost, showPilot, row.Passed));
        AddCost(1, 1, "FollowupCost", CostValue(row.FollowupCost, showFollowup));
        AddCost(1, 2, "Spent", Units(used));
        AddCost(2, 0, showFollowup ? "FinalRemaining" : "Remaining", Units(row.Budget - used));
    }

    private static string CostValue(long value, bool reached, bool ran = true) => !reached ? Text("ExpensesPending")
        : ran ? Units(value) : Text("NotRun");

    private void AddCost(int row, int column, string title, string value)
    {
        var content = new StackPanel { Margin = new Thickness(0, 7, 8, 2) };
        content.Children.Add(new TextBlock { Text = Text(title), Style = (Style)FindResource("Hint") });
        content.Children.Add(new TextBlock { Text = value, FontWeight = FontWeights.SemiBold });
        AddCell(CostGrid, content, row, column);
    }

    private void RenderResults(ReplayRow row)
    {
        PrepareGrid(ResultsGrid, 5, 4);
        ResultsGrid.ColumnDefinitions[0].Width = new GridLength(1.7, GridUnitType.Star);
        string[] headers = ["ArmLabel", "ValidationLabel", "TestLabel", "UpdateLabel", "CostLabel"];
        for (int column = 0; column < headers.Length; column++)
            AddResultCell(0, column, Text(headers[column]), true);

        AddArm(1, "ContinueArm", row.Continue);
        AddArm(2, "OperatorArm", row.Operator);
        AddArm(3, row.Passed ? "ExpansionArm" : "FallbackArm", row.Expansion);
        AddArm(4, "DuelArm", row.Duel);

        ReplayArm fixedSelected = row.Expanded ? row.Expansion : row.Operator;
        ValidationGap.Text = FormatGap("ValidationLabel", row.Duel.ValidationMse, fixedSelected.ValidationMse,
            Math.Min(row.Operator.ValidationMse, row.Expansion.ValidationMse));
        TestGap.Text = FormatGap("TestLabel", row.Duel.TestMse, fixedSelected.TestMse,
            Math.Min(row.Operator.TestMse, row.Expansion.TestMse));
    }

    private void AddArm(int index, string title, ReplayArm arm)
    {
        AddResultCell(index, 0, Text(title));
        AddResultCell(index, 1, arm.ValidationMse.ToString("F6", CultureInfo.CurrentCulture));
        AddResultCell(index, 2, arm.TestMse.ToString("F6", CultureInfo.CurrentCulture));
        AddResultCell(index, 3, Units(arm.Updates));
        AddResultCell(index, 4, Units(arm.Cost));
    }

    private void AddResultCell(int row, int column, string value, bool header = false)
    {
        var cell = new Border
        {
            Padding = new Thickness(5, 4, 5, 4),
            Child = new TextBlock { Text = value, FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal }
        };
        if (header || row == 4)
            cell.Background = (System.Windows.Media.Brush)FindResource("SoftAccentBrush");
        AddCell(ResultsGrid, cell, row, column);
    }

    private static string FormatGap(string label, double duel, double selected, double oracle) =>
        Format("GapMetrics", Text(label), Signed(duel - selected), Signed(selected - oracle), Signed(duel - oracle));

    private static string Signed(double value) => value == 0 ? "0" :
        value.ToString(Math.Abs(value) < 0.0000005 ? "+0.######E+0;-0.######E+0" : "+0.000000;-0.000000", CultureInfo.CurrentCulture);

    private static void PrepareGrid(Grid grid, int columns, int rows)
    {
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < rows; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private static void AddCell(Grid grid, UIElement child, int row, int column)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static Visibility VisibilityFor(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static string Units(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    private static string Score(double value) => value.ToString("G", CultureInfo.CurrentCulture);

    internal static string Text(string key) => (string)Application.Current.FindResource(key);

    internal static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, Text(key), arguments);
}
