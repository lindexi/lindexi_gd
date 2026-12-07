using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace MathGraph.LayerPlanner.Wpf;

public partial class MainWindow : Window
{
    private static readonly TimeSpan EditDelay = TimeSpan.FromMilliseconds(220);
    private readonly ObservableCollection<WidthRow> rows = [];
    private CancellationTokenSource? refreshRequest;
    private CancellationTokenSource? generationRequest;
    private LayerPlannerOptions? boundaryOptions;
    private LayerPlannerOptions? readyOptions;
    private int preferredLayerCount = 2;
    private bool updatingLayerCount;
    private bool widthConflict;

    public MainWindow()
    {
        InitializeComponent();
        WidthList.ItemsSource = rows;
        ClearPreview();
        InputP.TextChanged += Boundary_Changed;
        InputQ.TextChanged += Boundary_Changed;
        InputDegrees.TextChanged += Boundary_Changed;
        LayerCountPicker.SelectionChanged += LayerCount_Changed;
        Loaded += Window_Loaded;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        Boundary_Changed(sender, e);
    }

    private async void Boundary_Changed(object sender, RoutedEventArgs e)
    {
        InvalidateGeneration();
        refreshRequest?.Cancel();
        boundaryOptions = null;
        LayerCountPicker.IsEnabled = false;
        SetRowRanges("RangeUnavailable");

        if (!int.TryParse(InputP.Text, out var p) || p <= 0 || !int.TryParse(InputQ.Text, out var q) || q <= 0)
        {
            LayerHeading.Text = Texts.Get("InvalidBoundaries");
            return;
        }

        if (!TryReadDegrees(InputDegrees.Text, out var degrees))
        {
            LayerHeading.Text = Texts.Get("InvalidDegrees");
            return;
        }

        LayerHeading.Text = Texts.Get("SearchingLayers");
        SetRowRanges("RangePending");
        var options = new LayerPlannerOptions(p, q, 0, degrees);
        using var request = new CancellationTokenSource();
        refreshRequest = request;
        var token = request.Token;
        try
        {
            await Task.Delay(EditDelay, token);
            var ranges = await Task.Run(() => LayerPlanner.GetFeasibleLayerCounts(options, cancellationToken: token), token);
            token.ThrowIfCancellationRequested();
            var counts = ranges.SelectMany(range => Enumerable.Range(range.Min, range.Max - range.Min + 1)).ToArray();
            SetLayerCounts(counts);
            if (counts.Length == 0)
            {
                LayerHeading.Text = Texts.Get("NoLayerCounts");
                SetRowRanges("RangeUnavailable");
                return;
            }

            boundaryOptions = options;
            PrepareWidthRefresh(counts.Contains(preferredLayerCount) ? preferredLayerCount : counts[0]);
            await RefreshWidthsAsync(token);
        }
        catch (LayerPlannerBudgetExceededException ex) when (!token.IsCancellationRequested)
        {
            SetLayerCounts([]);
            SetRowRanges("RangeUnavailable");
            LayerHeading.Text = FormatBudget(ex);
        }
        catch (LayerPlannerBudgetExceededException) when (token.IsCancellationRequested)
        {
            // An edit superseded this result before the background call returned.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The newer edit owns the UI state.
        }
        finally
        {
            if (ReferenceEquals(refreshRequest, request))
                refreshRequest = null;
        }
    }

    private void SetLayerCounts(int[] counts)
    {
        updatingLayerCount = true;
        try
        {
            LayerCountPicker.ItemsSource = counts;
            LayerCountPicker.SelectedItem = counts.Contains(preferredLayerCount) ? preferredLayerCount : counts.FirstOrDefault();
            LayerCountPicker.IsEnabled = counts.Length != 0;
        }
        finally
        {
            updatingLayerCount = false;
        }
    }

    private async void LayerCount_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingLayerCount && boundaryOptions is not null && LayerCountPicker.SelectedItem is int count)
            await QueueWidthRefreshAsync(count);
    }

    private async void Width_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WidthRow.WidthText) && boundaryOptions is not null && LayerCountPicker.SelectedItem is int count)
            await QueueWidthRefreshAsync(count);
    }

    private async Task QueueWidthRefreshAsync(int count)
    {
        refreshRequest?.Cancel();
        using var request = new CancellationTokenSource();
        refreshRequest = request;
        try
        {
            PrepareWidthRefresh(count);
            await Task.Delay(EditDelay, request.Token);
            await RefreshWidthsAsync(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The newer edit owns the UI state.
        }
        finally
        {
            if (ReferenceEquals(refreshRequest, request))
                refreshRequest = null;
        }
    }

    private void PrepareWidthRefresh(int count)
    {
        InvalidateGeneration();
        preferredLayerCount = count;
        while (rows.Count > count)
        {
            rows[^1].PropertyChanged -= Width_Changed;
            rows.RemoveAt(rows.Count - 1);
        }
        while (rows.Count < count)
        {
            var row = new WidthRow(rows.Count + 1);
            row.PropertyChanged += Width_Changed;
            rows.Add(row);
        }
        SetRowRanges("RangePending");
        LayerHeading.Text = Texts.Get(count == 0 ? "Direct" : "SearchingWidths");
    }

    private void SetRowRanges(string message)
    {
        var text = Texts.Get(message);
        foreach (var row in rows)
            row.RangeText = text;
    }

    private async Task RefreshWidthsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (boundaryOptions is not { } options)
            return;

        var fixedWidths = new int?[rows.Count];
        var invalidWidth = Texts.Get("InvalidWidth");
        var valid = true;
        for (var i = 0; i < rows.Count; i++)
        {
            var text = rows[i].WidthText;
            if (string.IsNullOrWhiteSpace(text))
                continue;

            if (int.TryParse(text, out var width) && width > 0)
                fixedWidths[i] = width;
            else
            {
                valid = false;
                rows[i].RangeText = invalidWidth;
            }
        }
        if (!valid)
        {
            foreach (var row in rows.Where(row => row.RangeText != invalidWidth))
                row.RangeText = Texts.Get("RangeUnavailable");
            LayerHeading.Text = Texts.Get("FixWidthInput");
            return;
        }

        options = options with { LayerCount = fixedWidths.Length, FixedWidths = fixedWidths };
        readyOptions = options;
        UpdateStartButton();
        if (fixedWidths.Length == 0)
            return;

        var budgetExceeded = false;
        for (var i = 0; i < fixedWidths.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var layerIndex = i + 1;
            try
            {
                var (text, conflict) = await Task.Run(() => QueryWidth(options, layerIndex, fixedWidths[layerIndex - 1], token), token);
                token.ThrowIfCancellationRequested();
                rows[i].RangeText = text;
                widthConflict |= conflict;
                UpdateStartButton();
            }
            catch (LayerPlannerBudgetExceededException ex)
            {
                token.ThrowIfCancellationRequested();
                budgetExceeded = true;
                rows[i].RangeText = FormatBudget(ex);
            }
        }

        LayerHeading.Text = Texts.Get(widthConflict ? "WidthConflict" : budgetExceeded ? "WidthBudget" : "WidthsReady");
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (readyOptions is not { } options || widthConflict || generationRequest is not null)
            return;

        using var request = new CancellationTokenSource();
        generationRequest = request;
        var token = request.Token;
        UpdateStartButton();
        StatusText.Text = Texts.Get("Generating");
        try
        {
            var preview = await Task.Run(() => LayerPlanner.TryCreatePlan(options, cancellationToken: token) is { } plan
                ? PlanPreview.Create(plan, token) : null, token);
            token.ThrowIfCancellationRequested();
            ClearPreview();
            if (preview is null)
            {
                StatusText.Text = Texts.Get("NoPlan");
                return;
            }

            preview.Draw(Diagram);
            GraphInfo.Text = preview.GraphDescription;
            WiringInfo.Text = preview.WiringDescription;
            WiringGrid.ItemsSource = preview.Wiring;
            StatusText.Text = Texts.Get("Generated", preview.TotalConnections);
        }
        catch (LayerPlannerBudgetExceededException ex) when (!token.IsCancellationRequested)
        {
            StatusText.Text = FormatBudget(ex);
        }
        catch (LayerPlannerBudgetExceededException) when (token.IsCancellationRequested)
        {
            // An edit superseded this result before the background call returned.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The newer edit owns the preview.
        }
        finally
        {
            if (ReferenceEquals(generationRequest, request))
            {
                generationRequest = null;
                UpdateStartButton();
            }
        }
    }

    private void InvalidateGeneration()
    {
        generationRequest?.Cancel();
        generationRequest = null;
        readyOptions = null;
        widthConflict = false;
        UpdateStartButton();
        ClearPreview();
        StatusText.Text = string.Empty;
    }

    private void UpdateStartButton() => StartButton.IsEnabled = readyOptions is not null && !widthConflict && generationRequest is null;

    private void ClearPreview()
    {
        Diagram.Children.Clear();
        Diagram.Width = 0;
        Diagram.Height = 0;
        WiringGrid.ItemsSource = null;
        GraphInfo.Text = Texts.Get("EmptyGraph");
        WiringInfo.Text = Texts.Get("EmptyWiring");
    }

    protected override void OnClosed(EventArgs e)
    {
        refreshRequest?.Cancel();
        generationRequest?.Cancel();
        base.OnClosed(e);
    }

    private static bool TryReadDegrees(string text, out LayerDegree[] degrees)
    {
        degrees = [];
        if (string.IsNullOrWhiteSpace(text))
            return true;

        HashSet<LayerDegree> parsed = [];
        foreach (var part in text.Split([';', '；']))
        {
            var pair = part.Split([',', '，']);
            if (pair.Length != 2 || !int.TryParse(pair[0], out var input) || input <= 0
                || !int.TryParse(pair[1], out var output) || output <= 0)
                return false;
            parsed.Add(new(input, output));
        }
        degrees = [.. parsed];
        return true;
    }

    private static (string Text, bool Conflict) QueryWidth(LayerPlannerOptions options, int layerIndex, int? width,
        CancellationToken token)
    {
        var ranges = LayerPlanner.GetFeasibleWidths(options, layerIndex, cancellationToken: token);
        var conflict = width is int value && !ranges.Any(range => value >= range.Min && value <= range.Max);
        var text = ranges.Count == 0 ? Texts.Get("NoWidths") : string.Join(Texts.Get("RangeSeparator"), ranges.Select(range =>
        {
            token.ThrowIfCancellationRequested();
            return range.Min == range.Max ? range.Min.ToString() : Texts.Get("Interval", range.Min, range.Max);
        }));
        return (conflict ? text + Texts.Get("WidthConflictSuffix") : text, conflict || ranges.Count == 0);
    }

    private static string FormatBudget(LayerPlannerBudgetExceededException ex) => Texts.Get(
        ex.Budget == LayerPlannerBudget.PlanEdges ? "PlanBudget" : "SearchBudget", Texts.Get($"Budget{ex.Budget}"), ex.Limit);

    private sealed class WidthRow(int layerIndex) : INotifyPropertyChanged
    {
        private string widthText = string.Empty;
        private string rangeText = Texts.Get("RangePending");

        public string LayerLabel { get; } = Texts.Get("LayerLabel", layerIndex);
        public string WidthText
        {
            get => widthText;
            set => SetText(ref widthText, value, nameof(WidthText));
        }
        public string RangeText
        {
            get => rangeText;
            set => SetText(ref rangeText, value, nameof(RangeText));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void SetText(ref string field, string value, string propertyName)
        {
            if (field == value)
                return;
            field = value;
            PropertyChanged?.Invoke(this, new(propertyName));
        }
    }
}
