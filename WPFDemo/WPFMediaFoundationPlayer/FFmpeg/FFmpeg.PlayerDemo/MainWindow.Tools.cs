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
    private readonly List<string> _recentMedia = [];
    private CancellationTokenSource? _subtitleLoad;
    private bool _closing;
    private bool _showingLogs;
    private SubRipTrack? _subtitle;
    private TimeSpan _subtitleDelay;
    public string ToolNotice { get; private set; } = string.Empty;
    private bool _firstFrameSeen;
    private string? _lastFailureType;

    public bool ShowCaptions => HasSession && _subtitle != null;
    public string CaptionText { get; private set; } = string.Empty;

    private void AttachToolbarMenus()
    {
        if (Surface.Template?.FindName("More", Surface) is Button more)
            more.Click += (_, _) => RunToolAction("Window.MoreMenu", () => ShowMore(more));
        if (Surface.Template?.FindName("Feedback", Surface) is Button feedback)
            feedback.Click += OnFeedback;
        if (Surface.Template?.FindName("Subtitles", Surface) is Button subtitles)
            subtitles.Click += (_, _) => RunToolAction("Window.SubtitleMenu", () => ShowSubtitles(subtitles));
    }

    private void ShowMore(Button anchor)
    {
        var menu = CreateMenu(anchor);
        var recent = new MenuItem { Header = Strings.Current.RecentMedia.ToString(), IsEnabled = _recentMedia.Count != 0 };
        foreach (string path in _recentMedia)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = Path.GetFileName(path), MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = path
            };
            item.Click += (_, _) => OpenPath(path, "recent");
            recent.Items.Add(item);
        }
        menu.Items.Add(recent);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Strings.Current.Diagnostics, (_, _) => RunToolAction("Diagnostics.View", () =>
            MessageBox.Show(this, BuildDiagnostics(), Strings.Current.Diagnostics, MessageBoxButton.OK, MessageBoxImage.Information)));
        AddMenuItem(menu, Strings.Feedback, OnFeedback);
        AddMenuItem(menu, Strings.Current.OpenLogFolder, async (_, _) => await RevealLogsAsync(selectSession: false));
        menu.IsOpen = true;
    }

    private void RememberMedia(string path) => RunToolAction("Media.Recent.Update", () =>
    {
        string fullPath = Path.GetFullPath(path);
        _recentMedia.Remove(fullPath);
        _recentMedia.Insert(0, fullPath);
        if (_recentMedia.Count > 5) _recentMedia.RemoveAt(5);
    });

    private string RenderingSummary() => !HasSession ? Strings.Current.RenderingIdle :
        !Player.HasVideo ? Strings.Current.RenderingAudioOnly :
        !_firstFrameSeen ? Strings.Current.RenderingPending :
        Player.IsSoftwareRendering ? Strings.Current.RenderingSoftware : Strings.Current.RenderingHardware;

    private string BuildDiagnostics()
    {
        var text = Strings.Current;
        string state = _state switch
        {
            PlaybackState.Empty => text.StateEmpty,
            PlaybackState.Playing => text.StatePlaying,
            PlaybackState.Paused => text.StatePaused,
            PlaybackState.Stopped => text.StateStopped,
            PlaybackState.Ended => text.StateEnded,
            PlaybackState.Failed => text.StateFailed,
            _ => _state.ToString()
        };
        return text.DiagnosticsReport.ToString(
            DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.Version.ToString(), RenderingSummary(), state, TimeText,
            _lastFailureType ?? text.NoFailure.ToString());
    }

    private async void OnFeedback(object sender, RoutedEventArgs e) => await RevealLogsAsync(selectSession: true);

    private async Task RevealLogsAsync(bool selectSession)
    {
        if (_closing || _showingLogs) return;
        _showingLogs = true;
        string operation = selectSession ? "Feedback.RevealSession" : "Feedback.OpenFolder";
        LogAction(operation);
        try
        {
            string logPath = ManagedDiagnostics.LogPath;
            if (!Path.IsPathFullyQualified(logPath) || Path.GetDirectoryName(logPath) is not { } folder)
                throw new DirectoryNotFoundException();
            await Task.Run(() =>
            {
                if (selectSession) ManagedDiagnostics.Flush();
                else if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            });
            if (_closing) return;

            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string arguments = selectSession ? $"/select,\"{logPath}\"" : $"\"{folder}\"";
            using var process = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
            ShowToolNotice(null);
        }
        catch (Exception error) when (error is Win32Exception || IsFileOperationError(error))
        {
            ManagedDiagnostics.Record(operation, error);
            if (!_closing) ShowToolNotice(Strings.Current.FeedbackFailed);
        }
        finally { _showingLogs = false; }
    }

    private void ShowSubtitles(Button anchor)
    {
        var menu = CreateMenu(anchor);
        if (_subtitle != null)
        {
            string offset = Strings.Current.SubtitleOffset.ToString(_subtitleDelay.TotalSeconds.ToString("+0.0;-0.0;0.0", CultureInfo.CurrentCulture));
            menu.Items.Add(new MenuItem { Header = offset, IsEnabled = false });
        }
        AddMenuItem(menu, Strings.Current.SubtitleLoad, OnLoadSubtitleAsync, HasSession && _subtitleLoad == null);
        AddMenuItem(menu, Strings.Current.SubtitleClear, (_, _) =>
        {
            LogAction("Subtitles.Clear");
            SetSubtitle(null);
        }, _subtitle != null);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, Strings.Current.SubtitleEarlier, (_, _) => SetSubtitleDelay(_subtitleDelay - TimeSpan.FromMilliseconds(500)), _subtitle != null);
        AddMenuItem(menu, Strings.Current.SubtitleLater, (_, _) => SetSubtitleDelay(_subtitleDelay + TimeSpan.FromMilliseconds(500)), _subtitle != null);
        AddMenuItem(menu, Strings.Current.SubtitleReset, (_, _) => SetSubtitleDelay(TimeSpan.Zero), _subtitle != null && _subtitleDelay != TimeSpan.Zero);
        menu.IsOpen = true;
    }

    private async void OnLoadSubtitleAsync(object sender, RoutedEventArgs e)
    {
        if (_subtitleLoad != null || _closing || !HasSession) return;
        using var load = new CancellationTokenSource();
        _subtitleLoad = load;
        var cancellationToken = load.Token;
        string operation = "Subtitles.OpenDialog";
        LogAction(operation);
        try
        {
            var dialog = new OpenFileDialog { Title = Strings.Subtitles, Filter = Strings.Current.SubtitleFilter, AddExtension = false };
            if (dialog.ShowDialog(this) != true || cancellationToken.IsCancellationRequested)
            {
                LogAction("Subtitles.OpenDialog.Cancelled");
                return;
            }

            operation = "Subtitles.Load";
            ManagedDiagnostics.RegisterSubtitle(dialog.FileName);
            LogAction(operation);
            string path = dialog.FileName;
            var subtitle = await Task.Run(() => SubRipTrack.LoadAsync(path, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested || !HasSession) return;
            LogAction("Subtitles.Loaded");
            SetSubtitle(subtitle);
            ShowToolNotice(null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ManagedDiagnostics.Write("Subtitles.Load.Cancelled");
        }
        catch (Exception error) when (error is FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException || IsFileOperationError(error))
        {
            ManagedDiagnostics.Record(operation, error);
            if (!cancellationToken.IsCancellationRequested && HasSession) ShowToolNotice(Strings.Current.SubtitleLoadFailed);
        }
        finally
        {
            if (ReferenceEquals(_subtitleLoad, load)) _subtitleLoad = null;
        }
    }

    private void CancelSubtitleLoad()
    {
        var load = _subtitleLoad;
        _subtitleLoad = null;
        RunToolAction("Subtitles.Cancel", () => load?.Cancel());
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
        menu.SetResourceReference(Control.BackgroundProperty, "PlayerControlBackgroundBrush");
        menu.SetResourceReference(Control.ForegroundProperty, "PlayerForegroundBrush");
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

    private void ShowToolNotice(string? notice)
    {
        notice ??= string.Empty;
        if (ToolNotice == notice) return;
        ToolNotice = notice;
        NotifyPropertyChanged(nameof(ToolNotice));
        AnnounceNotice(nameof(ToolNotice), notice);
    }

    private static void RunToolAction(string operation, Action action)
    {
        try { action(); }
        catch (Exception error) when (IsFileOperationError(error) || error is Win32Exception or AggregateException)
        {
            ManagedDiagnostics.Record(operation, error);
        }
    }
}
