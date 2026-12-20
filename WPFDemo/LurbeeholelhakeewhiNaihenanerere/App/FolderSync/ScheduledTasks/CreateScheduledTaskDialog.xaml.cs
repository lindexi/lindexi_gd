using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FolderSync.Core;
using Microsoft.Win32;

namespace FolderSync.ScheduledTasks;

public partial class CreateScheduledTaskDialog : UserControl
{
    private readonly WorkItem job;
    private readonly Func<Task<bool>> saveAsync;
    private readonly Func<string, bool> inUse;
    internal event Action<string?>? Closed;

    internal CreateScheduledTaskDialog(WorkItem job, Func<Task<bool>> saveAsync, Func<string, bool> inUse)
    {
        this.job = job;
        this.saveAsync = saveAsync;
        this.inUse = inUse;
        InitializeComponent();
        TaskName.Text = job.Name;
        Hour.ItemsSource = Enumerable.Range(0, 24);
        Hour.SelectedIndex = 18;
        Minute.ItemsSource = Enumerable.Range(0, 60);
        Minute.SelectedIndex = 0;
        Weekday.ItemsSource = CultureInfo.GetCultureInfo("zh-CN").DateTimeFormat.DayNames;
        Weekday.SelectedIndex = (int)DayOfWeek.Monday;
        Repeat.SelectedValue = Frequency.Daily;
        RefreshActions();
        Loaded += (_, _) => Repeat.Focus();
    }

    private string Text(string key) => (string)FindResource(key);

    private void RefreshActions()
    {
        Hint.Visibility = job.Unsaved ? Visibility.Visible : Visibility.Collapsed;
        Create.Content = Text(job.Unsaved ? "SaveCreate" : "Create");
        Export.Content = Text(job.Unsaved ? "SaveExport" : "Export");
    }

    private void RepeatChanged(object sender, SelectionChangedEventArgs e)
    {
        var frequency = (Frequency)Repeat.SelectedValue;
        TimeRow.Visibility = frequency is Frequency.Daily or Frequency.Weekly ? Visibility.Visible : Visibility.Collapsed;
        Weekday.Visibility = frequency == Frequency.Weekly ? Visibility.Visible : Visibility.Collapsed;
        IntervalRow.Visibility = frequency == Frequency.Interval ? Visibility.Visible : Visibility.Collapsed;
        Error.Visibility = Visibility.Collapsed;
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Closed?.Invoke(null);

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
        e.Handled = true;
        Closed?.Invoke(null);
    }

    private void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    private void OpenScheduler(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskschd.msc")) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException || WorkspaceFile.IsFileError(error))
        {
            Trace.WriteLine($"[ScheduledTask][Open] Error={error}");
            ShowError(string.Format(Text("OpenFailed"), error.Message));
        }
    }

    private async void ExportClick(object sender, RoutedEventArgs e) => await SubmitAsync(true);
    private async void CreateClick(object sender, RoutedEventArgs e) => await SubmitAsync(false);

    private async Task SubmitAsync(bool export)
    {
        var frequency = (Frequency)Repeat.SelectedValue;
        var minutes = 0;
        if (frequency == Frequency.Interval)
        {
            var scale = Unit.SelectedIndex == 0 ? 1 : 60;
            if (!int.TryParse(Amount.Text, out var amount) || amount < 1 || amount > 31 * 1440 / scale)
            {
                ShowError(Text("InvalidInterval"));
                Amount.Focus();
                return;
            }
            minutes = amount * scale;
        }
        if (Environment.ProcessPath is not { } executable)
        {
            ShowError(Text("NoExecutable"));
            return;
        }
        var schedule = new ScheduledTask(frequency, new TimeOnly(Hour.SelectedIndex, Minute.SelectedIndex),
            (DayOfWeek)Weekday.SelectedIndex, TimeSpan.FromMinutes(minutes));
        Error.Visibility = Visibility.Collapsed;
        IsEnabled = false;
        string? destination = null;
        try
        {
            if (job.Unsaved && !await saveAsync()) return;
            RefreshActions();
            var file = job.FilePath!;
            var name = "FolderSync - " + Path.GetFileNameWithoutExtension(file);
            if (export)
            {
                var dialog = new SaveFileDialog { Filter = Text("FileFilter"), DefaultExt = ".xml", FileName = name + ".xml" };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                destination = dialog.FileName;
                if (inUse(destination))
                {
                    ShowError(Text("InvalidPath"));
                    return;
                }
            }
            var definition = schedule.Build(executable, file, string.Format(Text("Description"), job.Name, file));
            if (destination != null) await Task.Run(() => XmlFile.Write(destination, definition));
            else await Task.Run(() => ScheduledTask.Register($"{name} - {Guid.NewGuid():N}", definition));
            Closed?.Invoke(Text(export ? "Exported" : "Created"));
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error) || error is COMException or Win32Exception or InvalidOperationException
            or System.Reflection.TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException)
        {
            Trace.WriteLine($"[ScheduledTask][Submit] TaskFile={job.FilePath} Destination={destination} Frequency={frequency} Error={error}");
            var reason = error.GetBaseException().Message;
            ShowError(export ? string.Format(Text("ExportFailed"), destination, reason) : string.Format(Text("CreateFailed"), reason));
        }
        finally { IsEnabled = true; }
    }
}
