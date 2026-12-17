using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Controls;
using FolderSync.ScheduledTasks;

namespace FolderSync;

public partial class MainWindow
{
    private void CreateScheduleClick(object sender, RoutedEventArgs e)
    {
        var job = MenuTask(sender);
        var dialog = new CreateScheduledTaskDialog(job, () => SaveAsync(job, false),
            path => FindFile(path) != null || string.Equals(path, workspacePath, StringComparison.OrdinalIgnoreCase));
        editing = job;
        Pane.IsEnabled = PageHost.IsEnabled = Splitter.IsEnabled = FloatPane.IsEnabled = false;
        Grid.SetColumnSpan(dialog, 3);
        Panel.SetZIndex(dialog, 3);
        void CheckClosing(object? source, CancelEventArgs args)
        {
            if (!dialog.IsEnabled) args.Cancel = true;
        }
        Closing += CheckClosing;
        Shell.Children.Add(dialog);
        dialog.Closed += result =>
        {
            Closing -= CheckClosing;
            Shell.Children.Remove(dialog);
            editing = null;
            Pane.IsEnabled = PageHost.IsEnabled = Splitter.IsEnabled = FloatPane.IsEnabled = true;
            Tasks.Focus();
            if (result == null) return;
            var feedback = new ToolTip { Content = result, PlacementTarget = TaskTitle, Placement = PlacementMode.Bottom, IsOpen = true };
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) => { timer.Stop(); feedback.IsOpen = false; };
            timer.Start();
        };
    }
}
