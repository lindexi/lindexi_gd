using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BackupCodeApp.Core;
using Microsoft.Win32;

namespace BackupCodeApp.Desktop;

public partial class MainWindow : Window
{
    private readonly WorkspaceBackup _backup = new();
    private CancellationTokenSource? _cancellation;
    private BackupResult? _latestResult;
    private bool _latestResultIsExport;
    private bool _closeRequested;

    public MainWindow() => InitializeComponent();

    private void Path_TextChanged(object sender, TextChangedEventArgs e) => UpdateStartButton();

    private void UpdateStartButton()
    {
        if (StartButton is not null && ExportButton is not null)
        {
            var canStart = _cancellation is null && !string.IsNullOrWhiteSpace(SourcePath.Text)
                && !string.IsNullOrWhiteSpace(DestinationParent.Text);
            StartButton.IsEnabled = canStart;
            ExportButton.IsEnabled = canStart;
        }
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e) => Browse(SourcePath, "BrowseSource");

    private void BrowseDestination_Click(object sender, RoutedEventArgs e) => Browse(DestinationParent, "BrowseDestination");

    private void Browse(TextBox field, string title)
    {
        var dialog = new OpenFolderDialog { Title = Text(title) };
        if (Directory.Exists(field.Text))
        {
            dialog.InitialDirectory = field.Text;
        }

        if (dialog.ShowDialog(this) == true)
        {
            field.Text = dialog.FolderName;
        }
    }

    private bool ValidatePath(TextBox field, string path, string messageKey)
    {
        if (Path.IsPathFullyQualified(path))
        {
            return true;
        }

        SetStatus(Text("Failed"));
        Detail.Text = Text(messageKey);
        field.Focus();
        return false;
    }

    private async void StartBackup_Click(object sender, RoutedEventArgs e) => await RunAsync(exportOnly: false);

    private async void ExportManifest_Click(object sender, RoutedEventArgs e) => await RunAsync(exportOnly: true);

    private async Task RunAsync(bool exportOnly)
    {
        if (!(exportOnly ? ExportButton : StartButton).IsEnabled)
        {
            return;
        }

        var source = SourcePath.Text.Trim();
        var parent = DestinationParent.Text.Trim();
        if (!ValidatePath(SourcePath, source, "InvalidSourcePath") ||
            !ValidatePath(DestinationParent, parent, "InvalidDestinationPath"))
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);
        SetStatus(Text(exportOnly ? "Exporting" : "Running"));
        ResultPanel.Visibility = Visibility.Collapsed;
        Detail.Text = string.Empty;

        var progress = new LatestProgress();
        BackupProgress? displayedProgress = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        timer.Tick += (_, _) =>
        {
            if (!cancellation.IsCancellationRequested && progress.Value is { } update && !ReferenceEquals(update, displayedProgress))
            {
                displayedProgress = update;
                if (!exportOnly)
                {
                    Status.Text = FormatCounts(update.FilesCopied, update.DirectoryLinks, update.Warnings);
                }
                Detail.Text = update.RelativePath;
            }
        };
        timer.Start();

        try
        {
            var suffix = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var destination = Path.Combine(parent, exportOnly ? $"Backup-{suffix}.xml" : $"Backup-{suffix}");
            var result = await Task.Run(() => exportOnly
                ? _backup.ExportManifestAsync(source, destination, progress, cancellation.Token)
                : _backup.CreateAsync(source, destination, progress, cancellation.Token), cancellation.Token);
            _latestResult = result;
            _latestResultIsExport = exportOnly;
            TaskPanel.Visibility = Visibility.Collapsed;
            ShowResult(result, exportOnly ? "ExportCompleted" : "Completed", exportOnly);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus(Text("Canceled"));
            Detail.Text = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or Win32Exception or System.Xml.XmlException)
        {
            SetStatus(Text(exportOnly ? "ExportFailed" : "Failed"));
            Detail.Text = ex.Message;
        }
        finally
        {
            timer.Stop();
            if (TaskPanel.Visibility == Visibility.Visible && _latestResult is { } previous)
            {
                ShowResult(previous, "PreviousResult", _latestResultIsExport);
            }

            _cancellation = null;
            SetBusy(false);
            if (_closeRequested)
            {
                Close();
            }
        }
    }

    private void CancelBackup_Click(object sender, RoutedEventArgs e) => CancelBackup();

    private void CancelBackup()
    {
        _cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        SetStatus(Text("Canceling"));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _cancellation is null)
        {
            return;
        }

        if (_closeRequested || MessageBox.Show(this, Text("CloseConfirmation"), Title, MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        if (_cancellation is not null)
        {
            e.Cancel = true;
            _closeRequested = true;
            CancelBackup();
        }
    }

    private void OpenBackup_Click(object sender, RoutedEventArgs e) => OpenResult(Path.GetDirectoryName(_latestResult?.ManifestPath));

    private void OpenManifest_Click(object sender, RoutedEventArgs e) => OpenResult(_latestResult?.ManifestPath);

    private void OpenResult(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(this, string.Format(Text("OpenFailed"), ex.Message), Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetBusy(bool busy)
    {
        PathFields.IsEnabled = !busy;
        UpdateStartButton();
        StartButton.Visibility = ExportButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
        Activity.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Activity.IsIndeterminate = busy;
    }

    private void SetStatus(string message)
    {
        Status.Text = message;
        TaskPanel.Visibility = Visibility.Visible;
    }

    private void ShowResult(BackupResult result, string title, bool exportOnly)
    {
        var counts = exportOnly ? string.Format(Text("ExportCounts"), result.DirectoryLinks, result.Warnings)
            : FormatCounts(result.FilesCopied, result.DirectoryLinks, result.Warnings);
        ResultSummary.Text = string.Format(Text("ResultSummary"), Text(title), counts);
        OutputDirectory.Text = exportOnly ? result.ManifestPath : Path.GetDirectoryName(result.ManifestPath);
        ResultPanel.Visibility = Visibility.Visible;
    }

    private string FormatCounts(int files, int links, int warnings) => string.Format(Text("Counts"), files, links, warnings);

    private string Text(string key) => (string)FindResource(key);

    private sealed class LatestProgress : IProgress<BackupProgress>
    {
        private BackupProgress? _value;

        internal BackupProgress? Value => Volatile.Read(ref _value);

        void IProgress<BackupProgress>.Report(BackupProgress value) => Volatile.Write(ref _value, value);
    }
}
