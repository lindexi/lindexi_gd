using System.ComponentModel;
using System.Diagnostics;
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
    private WorkItem? syncOwner;
    private readonly StartupOptions startup;
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task InitializedWorkspace => initialized.Task;

    private bool switching, refreshPending;

    public MainWindow() : this(new StartupOptions()) { }

    internal MainWindow(StartupOptions options) : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderSync", "Workspace.xml"), options) { }

    /// <summary>使用指定的工作区文件打开同步窗口。</summary>
    public MainWindow(string workspacePath) : this(workspacePath, new StartupOptions()) { }

    /// <summary>恢复工作区并执行指定的启动操作。</summary>
    public MainWindow(string workspacePath, StartupOptions options)
    {
        startup = options;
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
                Heading.Text = Text(item.NoChanges ? "NoSync" : "Success");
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
        Apply.IsEnabled = syncOwner == null && writes + deletes > 0 && !item.Busy;
        ConfirmSync.IsEnabled = syncOwner == null;
        Apply.ToolTip = ConfirmSync.ToolTip = syncOwner != null && syncOwner != item ? string.Format(Text("SyncBusy"), syncOwner.Name) : null;
        Status.Text = item.Phase == Phase.Comparing ? Text(item.Cancelled ? "Stopping" : syncOwner == item ? "AutoComparing" : "Comparing") : item.Error ?? (item.Plan == null ? Text("Ready") :
            string.Format(Text("Summary"), writes, deletes) + (item.Configuration.Excluded?.Count > 0 ? Text("Filtered") : "")
            + (item.Plan.Selection.Protected ? Text("Protected") : ""));
    }

    private async void CompareClick(object sender, RoutedEventArgs e)
    {
        if (current is not { Busy: false } item) return;
        await StartAsync(item, RunMode.Compare);
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (current?.Plan == null || syncOwner != null) return;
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
        if (current is not { Phase: Phase.Review } item || syncOwner != null) return;
        await StartAsync(item, RunMode.Sync);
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
        var fraction = progress.FileFraction;
        Meter.IsIndeterminate = progress.Stage == SyncStage.RestoreTime;
        Meter.Value = (progress.Completed + fraction) / Math.Max(1, progress.Total);
        Percent.Text = Meter.IsIndeterminate ? "" : string.Format(Text("PhasePercent"), Meter.Value);
        Activity.Text = Text(progress.Stage.ToString());
        CurrentPath.Text = SyncPathDisplay.Format(progress.Path);
        Details.Text = string.Format(Text(checking ? "CheckedCount" : "DoneCount"), progress.Completed, progress.Total);
        if (progress.FileSize > 0) Details.Text += string.Format(Text("FileCount"), fraction);
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        current?.Operation?.Cancel();
        current?.Notify();
        Render();
    }

    private enum RunMode { Compare, Sync, CompareAndSync }

    private Task StartAsync(WorkItem item, RunMode mode) => item.Running = RunAsync(item, mode);

    private async Task CompareAsync(WorkItem item, CancellationToken token)
    {
        item.Reset();
        item.Phase = Phase.Comparing;
        item.Notify();
        Render();
        var config = item.Configuration;
        var plan = await LocalSync.CompareAsync(config, token);
        token.ThrowIfCancellationRequested();
        if (config.Excluded is { Count: > 0 }) plan.Filter(config.Excluded);
        Watch(plan.Items);
        item.Plan = plan;
    }

    private async Task RunAsync(WorkItem item, RunMode mode)
    {
        using var cancellation = new CancellationTokenSource();
        if (mode != RunMode.Compare) syncOwner = item;
        item.Operation = cancellation;
        item.Error = item.Summary = null;
        item.Progress = null;
        item.NoChanges = false;
        try
        {
            if (mode != RunMode.Sync) await CompareAsync(item, cancellation.Token);
            if (mode == RunMode.Compare)
            {
                item.Phase = Phase.Idle;
                return;
            }

            cancellation.Token.ThrowIfCancellationRequested();
            var plan = item.Plan!;
            var (writes, deletes) = plan.CountSelected();
            var config = item.Configuration;
            Trace.WriteLine($"[FolderSync][Sync] TaskFile={item.FilePath} Source={config.Source} Target={config.Target} Writes={writes} Deletes={deletes}");
            if (writes == 0 && deletes == 0)
            {
                item.NoChanges = true;
                item.Summary = Text(plan.Selection.Protected ? "ProtectedOnly" : config.Excluded?.Count > 0 ? "NoVisibleChanges" : "NoChanges");
            }
            else
            {
                item.Phase = Phase.Syncing;
                item.Notify();
                if (current == item) Render();
                await SynchronizeAsync(item, cancellation.Token);
                item.Summary = string.Format(Text("Completed"), writes, deletes);
                if (plan.Selection.Protected) item.Summary += Text("Protected");
            }
            item.Phase = Phase.Completed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            item.Error = Text(item.Phase == Phase.Syncing ? "Cancelled" : "CompareCancelled");
            item.Phase = Phase.Idle;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            Trace.WriteLine($"[FolderSync][Run] TaskFile={item.FilePath} Source={item.Configuration.Source} Target={item.Configuration.Target} Stage={item.Phase} Error={error}");
            item.Error = $"{Text(item.Phase == Phase.Syncing ? "Failed" : "CompareFailed")} {error.Message}";
            item.Phase = Phase.Failed;
        }
        finally
        {
            item.Operation = null;
            if (syncOwner == item) syncOwner = null;
            item.Notify();
            if (current == item) Render(); else RefreshSummary();
        }
    }
}
