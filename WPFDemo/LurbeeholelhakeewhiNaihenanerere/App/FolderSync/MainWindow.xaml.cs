using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FolderSync.Core;
using Microsoft.Win32;

namespace FolderSync;

public partial class MainWindow : Window
{
    private readonly string workspacePath;
    private WorkItem? current;
    private WorkItem? syncing;
    private bool switching, refreshPending;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderSync", "Workspace.xml")) { }

    /// <summary>使用指定的工作区文件打开同步窗口。</summary>
    public MainWindow(string workspacePath)
    {
        this.workspacePath = workspacePath;
        InitializeComponent();
        Loaded += LoadWorkspace;
    }

    private string Text(string key) => (string)FindResource(key);
    private IEnumerable<MenuItem> Filters => ActionHeader.ContextMenu.Items.OfType<MenuItem>().Where(i => i.Tag is Change);

    private void TaskChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tasks.SelectedItem is not WorkItem item) return;
        var scroll = FindScroll(Tree);
        if (current != null)
        {
            current.SettingsOpen = Settings.IsChecked == true;
            current.Offset = scroll?.VerticalOffset ?? 0;
        }
        current = item;
        switching = true;
        var config = item.Configuration;
        Settings.IsChecked = item.SettingsOpen;
        LeftPath.Text = config.Source;
        RightPath.Text = config.Target;
        Rules.Text = config.Rules;
        ContentCheck.IsChecked = config.CompareContent;
        foreach (var filter in Filters) filter.IsChecked = config.Excluded?.Contains((Change)filter.Tag) != true;
        switching = false;
        Render();
        scroll?.ScrollToVerticalOffset(item.Offset);
        ScheduleSave();
        if (compactOpen) TogglePane(sender, e);
    }

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScroll(child) is { } inner) return inner;
        }
        return null;
    }

    private void Render()
    {
        if (current is not { } item) return;
        var phase = item.Phase;
        var comparing = phase == Phase.Comparing;
        var modal = phase is Phase.Review or Phase.Syncing or Phase.Completed;
        TaskTitle.Text = item.Name;
        Workspace.Visibility = Footer.Visibility = item.Available ? Visibility.Visible : Visibility.Collapsed;
        Unavailable.Visibility = item.Available ? Visibility.Collapsed : Visibility.Visible;
        Problem.Text = item.Available ? "" : string.Format(Text("UnavailableTask"), item.FilePath, item.LoadError);
        Page.IsEnabled = !modal;
        Commands.IsEnabled = Workspace.IsEnabled = item.Available && !comparing;
        Stop.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        Stop.IsEnabled = !item.Cancelled;
        Progress.IsIndeterminate = comparing;
        Progress.Visibility = comparing ? Visibility.Visible : Visibility.Hidden;
        Compare.IsEnabled = !string.IsNullOrWhiteSpace(item.Configuration.Source) && !string.IsNullOrWhiteSpace(item.Configuration.Target);
        Compare.Content = Text(item.Plan == null ? "CompareLabel" : "Again");
        ActionHeader.Content = Text(item.Configuration.Excluded?.Count > 0 ? "FilteredActions" : "Actions");
        SelectVisible.DataContext = item.Plan?.Selection;
        Tree.ItemsSource = item.Plan?.Selection.VisibleChildren;
        Overlay.Visibility = modal ? Visibility.Visible : Visibility.Collapsed;
        Confirmation.Visibility = ConfirmSync.Visibility = phase == Phase.Review ? Visibility.Visible : Visibility.Collapsed;
        Work.Visibility = phase == Phase.Syncing ? Visibility.Visible : Visibility.Collapsed;
        ResultSummary.Visibility = phase == Phase.Completed ? Visibility.Visible : Visibility.Collapsed;
        Dismiss.Content = Text(phase switch { Phase.Completed => "CloseResult", Phase.Syncing => "CancelSync", _ => "CancelAction" });
        Dismiss.IsEnabled = !item.Cancelled;
        Meter.IsIndeterminate = false;
        switch (phase)
        {
            case Phase.Review:
                Heading.Text = Text("Review");
                var (writes, deletes) = item.Plan!.CountSelected();
                Confirmation.Text = string.Format(Text("Confirm"), writes, deletes);
                break;
            case Phase.Syncing:
                Heading.Text = Text(item.Cancelled ? "Cancelling" : "Applying");
                Activity.Text = Text("Preparing");
                Percent.Text = CurrentPath.Text = Details.Text = "";
                Meter.IsIndeterminate = true;
                if (item.Progress is { } progress) ShowProgress(progress);
                break;
            case Phase.Completed:
                Heading.Text = Text("Success");
                ResultSummary.Text = item.Summary;
                break;
        }
        RefreshSummary();
    }

    private void BrowseLeft(object sender, RoutedEventArgs e) => Browse(LeftPath);
    private void BrowseRight(object sender, RoutedEventArgs e) => Browse(RightPath);
    private void Browse(TextBox box)
    {
        var dialog = new OpenFolderDialog();
        if (Path.IsPathFullyQualified(box.Text)) dialog.InitialDirectory = box.Text;
        if (dialog.ShowDialog(this) == true) box.Text = dialog.FolderName;
    }

    private void SwapClick(object sender, RoutedEventArgs e) => (LeftPath.Text, RightPath.Text) = (RightPath.Text, LeftPath.Text);

    private void InputsChanged(object sender, RoutedEventArgs e)
    {
        if (switching || current == null) return;
        current.Edit(current.Configuration with { Source = LeftPath.Text, Target = RightPath.Text, Rules = Rules.Text, CompareContent = ContentCheck.IsChecked == true }, true);
        ScheduleSave();
        Render();
    }

    private void OpenFilter(object sender, RoutedEventArgs e)
    {
        ActionHeader.ContextMenu.PlacementTarget = ActionHeader;
        ActionHeader.ContextMenu.IsOpen = true;
    }

    private void ResetFilter(object sender, RoutedEventArgs e)
    {
        foreach (var filter in Filters) filter.IsChecked = true;
        FilterChanged(sender, e);
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var hidden = Filters.Where(i => !i.IsChecked).Select(i => (Change)i.Tag).ToHashSet();
        current.Edit(current.Configuration with { Excluded = hidden });
        current.Plan?.Filter(hidden);
        ScheduleSave();
        Render();
    }

    private void Watch(IReadOnlyList<SyncItem> items)
    {
        foreach (var item in items)
        {
            item.PropertyChanged += SelectionChanged;
            Watch(item.Children);
        }
    }

    private void SelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (refreshPending || e.PropertyName != nameof(SyncItem.Selected)) return;
        refreshPending = true;
        Dispatcher.InvokeAsync(RefreshSummary, DispatcherPriority.DataBind);
    }

    private void RefreshSummary()
    {
        refreshPending = false;
        if (current is not { } item) return;
        var (writes, deletes) = item.Plan?.CountSelected() ?? (0, 0);
        Apply.IsEnabled = syncing == null && writes + deletes > 0 && !item.Busy;
        ConfirmSync.IsEnabled = syncing == null;
        Apply.ToolTip = ConfirmSync.ToolTip = syncing != null && syncing != item ? string.Format(Text("SyncBusy"), syncing.Name) : null;
        Status.Text = item.Phase == Phase.Comparing ? Text(item.Cancelled ? "Stopping" : "Comparing") : item.Error ?? (item.Plan == null ? Text("Ready") :
            string.Format(Text("Summary"), writes, deletes) + (item.Configuration.Excluded?.Count > 0 ? Text("Filtered") : "")
            + (item.Plan.Selection.Protected ? Text("Protected") : ""));
    }

    private async void CompareClick(object sender, RoutedEventArgs e)
    {
        if (current is not { Busy: false } item) return;
        item.Reset();
        item.Running = RunAsync(item, false);
        await item.Running;
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (current?.Plan == null || syncing != null) return;
        current.Phase = Phase.Review;
        Render();
        Dismiss.Focus();
    }

    private void DismissClick(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        if (current.Busy) { StopClick(sender, e); return; }
        current.Phase = Phase.Idle;
        current.Notify();
        Render();
        if (Apply.IsEnabled) Apply.Focus(); else Compare.Focus();
    }

    private async void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (current is not { Phase: Phase.Review } item || syncing != null) return;
        syncing = item;
        item.Running = RunAsync(item, true);
        await item.Running;
    }

    private async Task SynchronizeAsync(WorkItem item, CancellationToken token)
    {
        var gate = new Lock();
        SyncProgress? pending = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            SyncProgress? snapshot;
            lock (gate) { snapshot = pending; pending = null; }
            if (snapshot is not { } progress || item.Cancelled || progress.Stage == SyncStage.Completed) return;
            item.Progress = progress;
            item.Notify();
            if (item == current) ShowProgress(progress);
        };
        timer.Start();
        try { await item.Plan!.ApplyAsync(token, progress => { lock (gate) pending = progress; }); }
        finally { timer.Stop(); }
    }

    private void ShowProgress(SyncProgress progress)
    {
        if (current?.Cancelled == true) return;
        var checking = progress.Stage == SyncStage.Verify;
        Heading.Text = Text(progress.Stage switch
        {
            SyncStage.Verify => "Verification",
            SyncStage.RestoreTime => "Finishing",
            _ => "Execution"
        });
        var fraction = progress.FileSize > 0 ? (double)progress.BytesCopied / progress.FileSize : 0;
        Meter.IsIndeterminate = progress.Stage == SyncStage.RestoreTime;
        Meter.Value = (progress.Completed + fraction) / Math.Max(1, progress.Total);
        Percent.Text = Meter.IsIndeterminate ? "" : string.Format(Text("PhasePercent"), Meter.Value);
        Activity.Text = Text(progress.Stage.ToString());
        CurrentPath.Text = progress.Path;
        Details.Text = string.Format(Text(checking ? "CheckedCount" : "DoneCount"), progress.Completed, progress.Total);
        if (progress.FileSize > 0) Details.Text += string.Format(Text("FileCount"), fraction);
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        current?.Operation?.Cancel();
        current?.Notify();
        Render();
    }

    private async Task RunAsync(WorkItem item, bool sync)
    {
        using var cancellation = new CancellationTokenSource();
        item.Operation = cancellation;
        item.Phase = sync ? Phase.Syncing : Phase.Comparing;
        item.Error = item.Summary = null;
        item.Progress = null;
        item.Notify();
        Render();
        try
        {
            if (sync)
            {
                var (writes, deletes) = item.Plan!.CountSelected();
                await SynchronizeAsync(item, cancellation.Token);
                item.Summary = string.Format(Text("Completed"), writes, deletes);
                item.Phase = Phase.Completed;
            }
            else
            {
                var config = item.Configuration;
                item.Plan = await SyncPlan.CompareAsync(config.Source, config.Target, config.Rules, config.CompareContent, cancellation.Token);
                if (config.Excluded is { Count: > 0 }) item.Plan.Filter(config.Excluded);
                Watch(item.Plan.Items);
                item.Phase = Phase.Idle;
            }
        }
        catch (OperationCanceledException)
        {
            item.Phase = Phase.Idle;
            item.Error = Text(sync ? "Cancelled" : "CompareCancelled");
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            item.Phase = Phase.Failed;
            item.Error = $"{Text(sync ? "Failed" : "CompareFailed")} {error.Message}";
        }
        finally
        {
            item.Operation = null;
            if (sync) syncing = null;
            item.Notify();
            if (current == item) Render(); else RefreshSummary();
        }
    }
}
