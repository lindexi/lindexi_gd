using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FolderSync.Core;
using Microsoft.Win32;

namespace FolderSync;

public partial class MainWindow
{
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Task workspaceWrite = Task.CompletedTask;
    private double paneSize = 240;
    private bool collapsed, compactOpen, exiting, ready;
    private WorkItem? editing;
    private IEnumerable<WorkItem> Jobs => Tasks.Items.Cast<WorkItem>();

    private async void LoadWorkspace(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadWorkspace;
        var initial = Text("Untitled");
        WorkItem? target = null;
        try
        {
            var state = await Task.Run(() => WorkspaceFile.Load(workspacePath));
            paneSize = state.Width;
            collapsed = state.Collapsed;
            foreach (var job in state.Tasks) Tasks.Items.Add(job);
            if (Tasks.Items.Count > 0) Tasks.SelectedIndex = state.Active;
            target = await OpenRequestAsync(startup, true);
            if (Tasks.Items.Count == 0) SelectTask(await Task.Run(() => WorkspaceFile.CreateDefault(workspacePath, initial)));
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            if (MessageBox.Show(this, $"{Text("WorkspaceError")}\n{workspacePath}\n{error.Message}", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                exiting = true;
                Close();
                return;
            }
            target = await OpenRequestAsync(startup, true);
            if (Tasks.Items.Count == 0) NewClick(sender, e);
        }
        LayoutPane();
        saveTimer.Tick += AutoSave;
        ready = Shell.IsEnabled = true;
        if (startup.TaskFile != null) ScheduleSave();
        initialized.SetResult();
        if (target != null) await StartAsync(target, RunMode.CompareAndSync);
    }

    internal async void Receive(object? sender, StartupOptions options)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (options.TaskFile == null) return;
        if (!Shell.IsEnabled || editing != null || exiting)
        {
            MessageBox.Show(this, Text("InstanceBusy"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Shell.IsEnabled = false;
        WorkItem? target;
        try { target = await OpenRequestAsync(options, false); }
        finally { Shell.IsEnabled = true; }
        if (target != null) await StartAsync(target, RunMode.CompareAndSync);
    }

    private async Task<WorkItem?> OpenRequestAsync(StartupOptions options, bool restoring)
    {
        if (options.TaskFile is not { } path) return null;
        var existing = FindFile(path);
        if (options.AutoSync)
        {
            var reason = existing is { Busy: true } ? "RunningTask" : existing is { Modified: true } ? "DraftConflict" :
                syncOwner != null ? "SyncBusy" : null;
            if (reason != null)
            {
                if (existing != null) SelectTask(existing);
                Trace.WriteLine($"[FolderSync][AutoSync] TaskFile={path} Reason={reason} ActiveTask={syncOwner?.Name}");
                MessageBox.Show(this, string.Format(Text(reason), reason == "SyncBusy" ? syncOwner?.Name : existing?.Name), Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
        }
        try
        {
            var reload = existing is { Available: false } || options.AutoSync && !restoring;
            var item = await OpenTaskAsync(path, reload ? existing : null);
            return options.AutoSync ? item : null;
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            ReportFile("OpenError", path, error);
            return null;
        }
    }

    private void ShellSizeChanged(object sender, SizeChangedEventArgs e) => LayoutPane();
    private void TogglePane(object sender, RoutedEventArgs e)
    {
        if (Shell.ActualWidth < 1060) compactOpen = !compactOpen;
        else
        {
            collapsed = !collapsed;
            ScheduleSave();
        }
        LayoutPane();
    }

    private void PaneResized(object sender, DragCompletedEventArgs e)
    {
        paneSize = PaneWidth.ActualWidth;
        ScheduleSave();
    }

    private void LayoutPane()
    {
        var available = Shell.ActualWidth - 850;
        var compact = available < 210;
        var show = compact ? compactOpen : !collapsed;
        HidePane.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FloatPane.Visibility = !show ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(Pane, compact ? 3 : 1);
        Grid.SetColumnSpan(PageHost, compact ? 3 : 1);
        Grid.SetColumn(PageHost, compact ? 0 : 2);
        Pane.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Pane.Width = compact ? paneSize : double.NaN;
        Pane.Background = compact ? SystemColors.WindowBrush : null;
        Pane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Splitter.Visibility = show && !compact ? Visibility.Visible : Visibility.Collapsed;
        PaneWidth.MinWidth = show && !compact ? 210 : 0;
        PaneWidth.MaxWidth = Math.Clamp(available, 210, 480);
        PaneWidth.Width = new GridLength(show && !compact ? Math.Min(paneSize, PaneWidth.MaxWidth) : 0);
    }

    private void NewClick(object sender, RoutedEventArgs e)
    {
        var name = Text("Untitled");
        var candidate = name;
        for (var suffix = 2; Jobs.Any(t => t.Name == candidate); suffix++) candidate = $"{name} {suffix}";
        SelectTask(new(new(candidate)));
    }

    private void SelectTask(WorkItem item)
    {
        if (!Tasks.Items.Contains(item)) Tasks.Items.Add(item);
        Tasks.SelectedItem = item;
        Tasks.ScrollIntoView(item);
    }

    private void MoreClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var row = (ListBoxItem)Tasks.ItemContainerGenerator.ContainerFromItem(button.DataContext);
        row.ContextMenu.PlacementTarget = row;
        row.ContextMenu.Placement = PlacementMode.Bottom;
        row.ContextMenu.IsOpen = true;
    }

    private WorkItem? FindFile(string path) => Jobs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
    private static WorkItem MenuTask(object sender) => (WorkItem)((MenuItem)sender).DataContext;

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Text("TaskFiles"), Multiselect = true };
        if (dialog.ShowDialog(this) == true) await OpenAsync(dialog.FileNames);
    }

    private void TaskDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void TaskDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) await OpenAsync(files);
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        if (current?.FilePath is { } path) await OpenAsync([path], current);
    }

    private async void LocateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Text("TaskFiles") };
        if (dialog.ShowDialog(this) == true) await OpenAsync(dialog.FileNames, current);
    }

    private async Task OpenAsync(string[] files, WorkItem? replace = null)
    {
        Shell.IsEnabled = false;
        try
        {
            foreach (var path in files)
            {
                try { await OpenTaskAsync(path, replace); }
                catch (Exception error) when (WorkspaceFile.IsFileError(error)) { ReportFile("OpenError", path, error); }
            }
        }
        finally { Shell.IsEnabled = true; }
    }

    private async Task<WorkItem> OpenTaskAsync(string path, WorkItem? replace)
    {
        if (FindFile(path) is { } existing && existing != replace)
        {
            SelectTask(existing);
            return existing;
        }
        var config = await Task.Run(() => SyncConfiguration.Load(path));
        var job = new WorkItem(config, path);
        if (replace != null) Tasks.Items[Tasks.Items.IndexOf(replace)] = job;
        SelectTask(job);
        return job;
    }

    private void ReportFile(string key, string path, Exception error)
    {
        Trace.WriteLine($"[FolderSync][{key}] Path={path} Error={error}");
        MessageBox.Show(this, $"{Text(key)}\n{path}\n\n{error.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void SaveClick(object sender, RoutedEventArgs e) => await SaveAsync(MenuTask(sender), false);
    private async void SaveAsClick(object sender, RoutedEventArgs e) => await SaveAsync(MenuTask(sender), true);

    private async Task<bool> SaveAsync(WorkItem job, bool saveAs)
    {
        var path = job.FilePath;
        if (saveAs || path == null)
        {
            var dialog = new SaveFileDialog { Filter = Text("TaskFiles"), DefaultExt = ".foldersync", FileName = string.Join('_', job.Name.Split(Path.GetInvalidFileNameChars())) };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
            if (FindFile(path) is { } other && other != job || string.Equals(path, workspacePath, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, Text("InUse"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
        }
        Shell.IsEnabled = false;
        try
        {
            await Task.Run(() => job.Configuration.Save(path));
            job.Saved(path);
            ScheduleSave();
            return true;
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            ReportFile("TaskSaveError", path, error);
            return false;
        }
        finally { Shell.IsEnabled = true; }
    }

    private async void LocationClick(object sender, RoutedEventArgs e)
    {
        var path = MenuTask(sender).FilePath;
        if (path == null) return;
        try
        {
            await Task.Run(() => Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true })?.Dispose());
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error) || error is Win32Exception or InvalidOperationException)
        { ReportFile("LocationError", path, error); }
    }

    private void RenameClick(object sender, RoutedEventArgs e) => ShowTaskDialog(MenuTask(sender), true);
    private async void RemoveClick(object sender, RoutedEventArgs e)
    {
        var job = MenuTask(sender);
        if (!job.CanRemove) return;
        if (job.Modified) ShowTaskDialog(job, false);
        else await RemoveAsync(job);
    }

    private void ShowTaskDialog(WorkItem job, bool rename)
    {
        editing = job;
        Pane.IsEnabled = PageHost.IsEnabled = Splitter.IsEnabled = false;
        TaskDialog.Visibility = Visibility.Visible;
        NameInput.Visibility = rename ? Visibility.Visible : Visibility.Collapsed;
        RemoveHint.Visibility = Discard.Visibility = rename ? Visibility.Collapsed : Visibility.Visible;
        RemoveHint.Text = Text(job.HasFile ? "RemoveSaved" : "RemoveDraft");
        DialogTitle.Text = rename ? Text("Rename") : string.Format(Text("RemoveTitle"), job.Name);
        AcceptTask.Content = Text(rename ? "AcceptName" : "SaveRemove");
        NameInput.Text = job.Name;
        if (rename) { NameInput.SelectAll(); NameInput.Focus(); }
        else AcceptTask.Focus();
    }

    private void NameChanged(object sender, TextChangedEventArgs e) => AcceptTask.IsEnabled = !string.IsNullOrWhiteSpace(NameInput.Text);

    private void CancelDialog(object sender, RoutedEventArgs e)
    {
        editing = null;
        TaskDialog.Visibility = Visibility.Collapsed;
        Pane.IsEnabled = PageHost.IsEnabled = Splitter.IsEnabled = true;
    }

    private async void AcceptClick(object sender, RoutedEventArgs e)
    {
        if (editing is not { } job) return;
        if (NameInput.IsVisible)
        {
            var name = NameInput.Text.Trim();
            if (name != job.Name)
            {
                job.Edit(job.Configuration with { Name = name });
                ScheduleSave();
            }
            if (job == current) TaskTitle.Text = name;
        }
        else
        {
            if (!await SaveAsync(job, false)) return;
            await RemoveAsync(job);
        }
        CancelDialog(sender, e);
    }

    private async void DiscardClick(object sender, RoutedEventArgs e)
    {
        if (editing is not { } job) return;
        await RemoveAsync(job);
        CancelDialog(sender, e);
    }

    private async Task RemoveAsync(WorkItem job)
    {
        if (!job.CanRemove) return;
        if (job.Busy && job.Running is { } running)
        {
            Shell.IsEnabled = false;
            job.Operation?.Cancel();
            try { await running; }
            finally { Shell.IsEnabled = true; }
        }
        var index = Tasks.Items.IndexOf(job);
        Tasks.Items.Remove(job);
        ScheduleSave();
        if (Tasks.Items.Count == 0) NewClick(this, new());
        else if (Tasks.SelectedIndex < 0) Tasks.SelectedIndex = Math.Min(index, Tasks.Items.Count - 1);
    }

    private void ScheduleSave()
    {
        if (!ready) return;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private async void AutoSave(object? sender, EventArgs e)
    {
        if (!workspaceWrite.IsCompleted) return;
        saveTimer.Stop();
        try { await WriteWorkspaceAsync(); }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            ReportFile("DraftSaveError", workspacePath, error);
        }
    }

    private Task WriteWorkspaceAsync()
    {
        var snapshot = new WorkspaceFile(Jobs.ToList(), Tasks.SelectedIndex, paneSize, collapsed).Snapshot();
        return workspaceWrite = Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(workspacePath))!);
            XmlFile.Write(workspacePath, snapshot);
        });
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (exiting || e.Cancel) return;
        e.Cancel = true;
        if (!ready || !Shell.IsEnabled) return;
        if (syncOwner?.Phase == Phase.Syncing && MessageBox.Show(this, Text("ExitSync"), Title, MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Shell.IsEnabled = false;
        saveTimer.Stop();
        var running = Jobs.Where(t => t.Busy).ToArray();
        foreach (var job in running) job.Operation?.Cancel();
        await Task.WhenAll(running.Select(t => t.Running!));
        try
        {
            if (!workspaceWrite.IsCompleted) await workspaceWrite;
            await WriteWorkspaceAsync();
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error))
        {
            ReportFile("WorkspaceSaveError", workspacePath, error);
            Shell.IsEnabled = true;
            return;
        }
        exiting = true;
        Close();
    }
}
