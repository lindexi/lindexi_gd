using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FolderSync.Core;
using Microsoft.Win32;

namespace FolderSync;

public partial class MainWindow : Window
{
    private sealed record Preferences(string Rules, bool CompareContent);
    private readonly string settingsFile;
    private SyncPlan? plan;
    private CancellationTokenSource? operation;
    private bool refreshPending;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderSync", "settings.json")) { }

    /// <summary>使用指定的设置文件打开同步窗口。</summary>
    public MainWindow(string settingsFile)
    {
        this.settingsFile = settingsFile;
        InitializeComponent();
        Loaded += LoadPreferences;
    }

    private string Text(string key) => (string)FindResource(key);

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private async void LoadPreferences(object sender, RoutedEventArgs e)
    {
        Page.IsEnabled = false;
        try
        {
            var preferences = await Task.Run(() => File.Exists(settingsFile)
                ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settingsFile)) ?? throw new JsonException(settingsFile)
                : null);
            if (preferences == null || !IsLoaded) return;
            Rules.Text = preferences.Rules;
            ContentCheck.IsChecked = preferences.CompareContent;
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            if (!IsLoaded) return;
            Settings.IsChecked = true;
            Report("SettingsError", error);
        }
        finally { Page.IsEnabled = true; }
    }

    private void Report(string key, Exception error)
    {
        Status.Text = Text(key);
        MessageBox.Show(this, $"{Status.Text}\n\n{error.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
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
        if (plan != null) Reset();
    }

    private void Reset()
    {
        plan = null;
        SelectVisible.DataContext = null;
        Tree.ItemsSource = null;
        Apply.IsEnabled = false;
        Compare.Content = Text("CompareLabel");
        Status.Text = Text("Ready");
    }

    private IEnumerable<MenuItem> Filters => ActionHeader.ContextMenu.Items.OfType<MenuItem>().Where(i => i.Tag is Change);

    private void OpenFilter(object sender, RoutedEventArgs e)
    {
        ActionHeader.ContextMenu.PlacementTarget = ActionHeader;
        ActionHeader.ContextMenu.IsOpen = true;
    }

    private void ResetFilter(object sender, RoutedEventArgs e)
    {
        foreach (var filter in Filters) filter.IsChecked = true;
        ApplyFilter();
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var hidden = Filters.Where(i => !i.IsChecked).Select(i => (Change)i.Tag).ToHashSet();
        ActionHeader.Content = Text(hidden.Count == 0 ? "Actions" : "FilteredActions");
        if (plan == null) return;
        plan.Filter(hidden);
        Tree.ItemsSource = plan.Selection.VisibleChildren;
        RefreshSummary();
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
        if (refreshPending) return;
        refreshPending = true;
        Dispatcher.InvokeAsync(RefreshSummary, DispatcherPriority.DataBind);
    }

    private void RefreshSummary()
    {
        refreshPending = false;
        if (plan == null || operation != null) return;
        var (writes, deletes) = plan.CountSelected();
        Apply.IsEnabled = writes + deletes > 0;
        Status.Text = string.Format(Text("Summary"), writes, deletes)
            + (Filters.Any(i => !i.IsChecked) ? Text("Filtered") : "")
            + (plan.Selection.Protected ? Text("Protected") : "");
    }

    private async void CompareClick(object sender, RoutedEventArgs e) => await RunAsync(null);

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (plan == null) return;
        var (writes, deletes) = plan.CountSelected();
        Page.IsEnabled = false;
        ResultSummary.Visibility = Visibility.Collapsed;
        Dismiss.Content = Text("CancelAction");
        Heading.Text = Text("Review");
        Confirmation.Text = string.Format(Text("Confirm"), writes, deletes);
        Confirmation.Visibility = ConfirmSync.Visibility = Overlay.Visibility = Visibility.Visible;
        Work.Visibility = Visibility.Collapsed;
        Dismiss.IsEnabled = true;
        Dismiss.Focus();
    }

    private void DismissClick(object sender, RoutedEventArgs e)
    {
        if (operation == null)
        {
            CloseOverlay();
            if (Apply.IsEnabled) Apply.Focus();
            else Compare.Focus();
            return;
        }
        Heading.Text = Text("Cancelling");
        Dismiss.IsEnabled = false;
        operation.Cancel();
    }

    private void CloseOverlay()
    {
        Overlay.Visibility = Visibility.Collapsed;
        Page.IsEnabled = true;
    }

    private async void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (plan == null) return;
        Heading.Text = Text("Applying");
        Confirmation.Visibility = ConfirmSync.Visibility = Visibility.Collapsed;
        Work.Visibility = Visibility.Visible;
        Activity.Text = Text("Preparing");
        Percent.Text = CurrentPath.Text = Details.Text = string.Empty;
        Meter.Value = 0;
        Meter.IsIndeterminate = true;
        Dismiss.Focus();
        await RunAsync(plan);
    }

    private async Task SynchronizeAsync(SyncPlan preview, CancellationToken token)
    {
        var gate = new Lock();
        SyncProgress? pending = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            SyncProgress? snapshot;
            lock (gate)
            {
                snapshot = pending;
                pending = null;
            }
            if (snapshot is { } progress) ShowProgress(progress);
        };
        timer.Start();
        try
        {
            await preview.ApplyAsync(token, progress => { lock (gate) pending = progress; });
        }
        finally { timer.Stop(); }
    }

    private void ShowProgress(SyncProgress progress)
    {
        if (operation?.IsCancellationRequested == true || progress.Stage == SyncStage.Completed) return;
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
        Percent.Text = Meter.IsIndeterminate ? string.Empty : string.Format(Text("PhasePercent"), Meter.Value);
        Activity.Text = Text(progress.Stage.ToString());
        CurrentPath.Text = progress.Path;
        Details.Text = string.Format(Text(checking ? "CheckedCount" : "DoneCount"), progress.Completed, progress.Total);
        if (progress.FileSize > 0) Details.Text += string.Format(Text("FileCount"), fraction);
    }

    private void StopClick(object sender, RoutedEventArgs e) => operation?.Cancel();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (operation != null)
        {
            operation.Cancel();
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    private async Task RunAsync(SyncPlan? preview)
    {
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        Commands.IsEnabled = Workspace.IsEnabled = false;
        Progress.Visibility = Stop.Visibility = preview == null ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = preview == null;
        if (preview == null) Reset();
        Status.Text = preview == null ? Text("Comparing") : string.Empty;
        try
        {
            if (preview == null)
            {
                var preferences = new Preferences(Rules.Text, ContentCheck.IsChecked == true);
                try
                {
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile)!);
                        File.WriteAllText(settingsFile, JsonSerializer.Serialize(preferences));
                    }, cancellation.Token);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    Report("SaveError", error);
                    return;
                }
                plan = await SyncPlan.CompareAsync(LeftPath.Text, RightPath.Text, preferences.Rules, preferences.CompareContent, cancellation.Token);
                ApplyFilter();
                SelectVisible.DataContext = plan.Selection;
                Watch(plan.Items);
            }
            else
            {
                Apply.IsEnabled = false;
                var (writes, deletes) = preview.CountSelected();
                await SynchronizeAsync(preview, cancellation.Token);
                Work.Visibility = Visibility.Collapsed;
                Heading.Text = Text("Success");
                Dismiss.Content = Text("CloseResult");
                Dismiss.IsEnabled = true;
                Dismiss.Focus();
                ResultSummary.Text = string.Format(Text("Completed"), writes, deletes);
                Compare.Content = Text("Again");
                ResultSummary.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { Status.Text = Text(preview == null ? "CompareCancelled" : "Cancelled"); }
        catch (Exception error) when (IsFileError(error)) { Report(preview == null ? "CompareFailed" : "Failed", error); }
        finally
        {
            if (preview != null)
            {
                Tree.ItemsSource = preview.Selection.VisibleChildren;
                if (ResultSummary.Visibility != Visibility.Visible) CloseOverlay();
            }
            operation = null;
            Commands.IsEnabled = Workspace.IsEnabled = true;
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Hidden;
            Stop.Visibility = Visibility.Collapsed;
            RefreshSummary();
        }
    }
}
