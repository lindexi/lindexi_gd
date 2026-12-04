using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace FFmpeg.PlayerDemo;

internal partial class MainWindow
{
    private readonly CancellationTokenSource _windowLifetime = new();
    private bool _closing;
    private SubRipTrack? _subtitle;
    private TimeSpan _subtitleDelay;
    private bool _loadingSubtitle;
    private int _sourceVersion;
    private bool _firstFrameSeen;
    private string? _lastFailureType;

    public bool ShowCaptions => HasSession && _subtitle != null;
    public string CaptionText { get; private set; } = string.Empty;

    private void AttachToolbarMenus()
    {
        if (Surface.Template.FindName("More", Surface) is Button more)
            more.Click += (_, _) => ShowMore(more);
        if (Surface.Template.FindName("Feedback", Surface) is Button feedback)
            feedback.Click += OnFeedback;
        if (Surface.Template.FindName("Subtitles", Surface) is Button subtitles)
            subtitles.Click += (_, _) => ShowSubtitles(subtitles);
    }

    private void ShowMore(Button anchor)
    {
        var menu = CreateMenu(anchor);
        menu.Items.Add(new MenuItem { Header = RenderingSummary(), IsEnabled = false });
        menu.Items.Add(new MenuItem { Header = Strings.Get("RenderingPolicy"), IsEnabled = false });
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Strings.Get("Diagnostics"), (_, _) =>
        {
            LogAction("Diagnostics.View");
            MessageBox.Show(this, BuildDiagnostics(), Strings.Get("Diagnostics"), MessageBoxButton.OK, MessageBoxImage.Information);
        });
        AddMenuItem(menu, Strings.Feedback, OnFeedback);
        AddMenuItem(menu, Strings.Get("OpenLogFolder"), (_, _) => RevealLogs(selectSession: false));
        menu.IsOpen = true;
    }

    private string RenderingSummary() => !HasSession ? Strings.Get("RenderingIdle") :
        !Player.HasVideo ? Strings.Get("RenderingAudioOnly") :
        !_firstFrameSeen ? Strings.Get("RenderingPending") :
        Strings.Get(Player.IsSoftwareRendering ? "RenderingSoftware" : "RenderingHardware");

    private string BuildDiagnostics() => string.Format(CultureInfo.CurrentCulture, Strings.Get("DiagnosticsReport"),
        DateTimeOffset.Now, RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture, Environment.Version,
        RenderingSummary(), Strings.Get($"State{_state}"),
        TimeText, _lastFailureType ?? Strings.Get("NoFailure"));

    private void OnFeedback(object sender, RoutedEventArgs e) => RevealLogs(selectSession: true);

    private void RevealLogs(bool selectSession)
    {
        if (_closing) return;
        string operation = selectSession ? "Feedback.RevealSession" : "Feedback.OpenFolder";
        LogAction(operation);
        try
        {
            string logPath = ManagedDiagnostics.LogPath;
            string folder = Path.GetDirectoryName(logPath)!;
            if (selectSession) ManagedDiagnostics.Flush();
            else if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();

            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string arguments = selectSession ? $"/select,\"{logPath}\"" : $"\"{folder}\"";
            using var process = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
        }
        catch (Exception error) when (error is Win32Exception || IsFileOperationError(error))
        {
            ManagedDiagnostics.Record(operation, error);
            ShowToolMessage(Strings.Feedback, "FeedbackFailed");
        }
    }

    private void ShowSubtitles(Button anchor)
    {
        var menu = CreateMenu(anchor);
        if (_subtitle != null)
        {
            string offset = string.Format(CultureInfo.CurrentCulture, Strings.Get("SubtitleOffset"), _subtitleDelay.TotalSeconds);
            menu.Items.Add(new MenuItem { Header = offset, IsEnabled = false });
        }
        AddMenuItem(menu, Strings.Get("SubtitleLoad"), OnLoadSubtitleAsync, HasSession && !_loadingSubtitle);
        AddMenuItem(menu, Strings.Get("SubtitleClear"), (_, _) =>
        {
            LogAction("Subtitles.Clear");
            SetSubtitle(null);
        }, _subtitle != null);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Strings.Get("SubtitleEarlier"), (_, _) => SetSubtitleDelay(_subtitleDelay - TimeSpan.FromMilliseconds(500)), _subtitle != null);
        AddMenuItem(menu, Strings.Get("SubtitleLater"), (_, _) => SetSubtitleDelay(_subtitleDelay + TimeSpan.FromMilliseconds(500)), _subtitle != null);
        AddMenuItem(menu, Strings.Get("SubtitleReset"), (_, _) => SetSubtitleDelay(TimeSpan.Zero), _subtitle != null && _subtitleDelay != TimeSpan.Zero);
        menu.IsOpen = true;
    }

    private async void OnLoadSubtitleAsync(object sender, RoutedEventArgs e)
    {
        if (_loadingSubtitle || _closing || !HasSession) return;
        int sourceVersion = _sourceVersion;
        var cancellationToken = _windowLifetime.Token;
        _loadingSubtitle = true;
        string operation = "Subtitles.OpenDialog";
        LogAction(operation);
        try
        {
            var dialog = new OpenFileDialog { Title = Strings.Subtitles, Filter = Strings.Get("SubtitleFilter") };
            if (dialog.ShowDialog(this) != true || cancellationToken.IsCancellationRequested || sourceVersion != _sourceVersion)
            {
                LogAction("Subtitles.OpenDialog.Cancelled");
                return;
            }

            operation = "Subtitles.Load";
            ManagedDiagnostics.RegisterSubtitle(dialog.FileName);
            LogAction(operation);
            await LoadSubtitleAsync(dialog.FileName, sourceVersion, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is FormatException || IsFileOperationError(error))
        {
            ManagedDiagnostics.Record(operation, error, PlaybackContext());
            if (!cancellationToken.IsCancellationRequested && sourceVersion == _sourceVersion && HasSession)
                ShowToolMessage(Strings.Subtitles, "SubtitleLoadFailed");
        }
        finally { _loadingSubtitle = false; }
    }

    private async Task LoadSubtitleAsync(string path, int sourceVersion, CancellationToken cancellationToken)
    {
        var subtitle = await SubRipTrack.LoadAsync(path, cancellationToken);
        if (!cancellationToken.IsCancellationRequested && sourceVersion == _sourceVersion && HasSession)
        {
            LogAction("Subtitles.Loaded");
            SetSubtitle(subtitle);
        }
    }

    private void SetSubtitle(SubRipTrack? subtitle)
    {
        _subtitle = subtitle;
        NotifyPropertyChanged(nameof(ShowCaptions));
        SetSubtitleDelay(TimeSpan.Zero);
    }

    private void SetSubtitleDelay(TimeSpan delay)
    {
        if (_subtitleDelay != delay) LogAction("Subtitles.Delay", $"offset={delay:c}");
        _subtitleDelay = delay;
        UpdateCaption(Player.Position);
    }

    private void UpdateCaption(TimeSpan position)
    {
        string text = HasSession && _state != PlaybackState.Ended ? _subtitle?.GetText(position - _subtitleDelay) ?? string.Empty : string.Empty;
        if (CaptionText == text) return;
        CaptionText = text;
        NotifyPropertyChanged(nameof(CaptionText));
    }

    private ContextMenu CreateMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Top };
        menu.Background = (System.Windows.Media.Brush)FindResource("PlayerControlBackgroundBrush");
        menu.Foreground = (System.Windows.Media.Brush)FindResource("PlayerForegroundBrush");
        return menu;
    }

    private static void AddMenuItem(ContextMenu menu, string header, RoutedEventHandler handler, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.SetBinding(Control.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = menu });
        item.Click += handler;
        menu.Items.Add(item);
    }

    private static bool IsFileOperationError(Exception error) => error is IOException or UnauthorizedAccessException or
        SecurityException or ArgumentException or InvalidOperationException or NotSupportedException or ExternalException;

    private void ShowToolMessage(string title, string messageKey, MessageBoxImage image = MessageBoxImage.Warning)
    {
        try
        {
            MessageBox.Show(this, Strings.Get(messageKey), title, MessageBoxButton.OK, image);
        }
        catch (Exception error)
        {
            ManagedDiagnostics.Record("Window.ToolMessage", error);
        }
    }
}
