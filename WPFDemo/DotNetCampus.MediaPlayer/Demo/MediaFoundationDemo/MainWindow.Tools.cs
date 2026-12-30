using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MediaPlayerDemo.Subtitles;
using Microsoft.Win32;

namespace MediaPlayerDemo;

public partial class MainWindow
{
    private SessionLog? _log;
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _readingTracks;
    private IReadOnlyList<Cue> _cues = [];
    private string? _subtitleNotice;
    private TimeSpan[] _latestEnds = [];
    private TimeSpan _captionStart;
    private TimeSpan _captionEnd;
    private string _captionText = string.Empty;
    private TimeSpan _delay;

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // HWND 子窗口的右键菜单请求不经过 WPF 路由事件。
        const int WM_CONTEXTMENU = 0x007B;
        if (message == WM_CONTEXTMENU && wParam != hwnd && Player.IsVisible)
        {
            handled = Attempt
            (
                "SubtitleMenu", () =>
                {
                    Surface.ContextMenu.PlacementTarget = Surface;
                    Surface.ContextMenu.IsOpen = true;
                }
            );
        }

        return 0;
    }

    private void OnSubtitleMenu(object sender, RoutedEventArgs e) => RefreshSubtitleMenu();

    private string? LocalSource => Uri.TryCreate(_source, UriKind.Absolute, out var uri)
        ? uri.IsFile ? uri.LocalPath : null
        : _source;

    private void RefreshSubtitleMenu()
    {
        LoadSubtitle.IsEnabled = Ready && _loading == null;
        ReadTracks.IsEnabled = Ready && LocalSource != null && _readingTracks == null;
        ReadTracks.Header = _readingTracks == null
            ? Lang.Current.ReadTracks.ToString()
            : Lang.Current.ReadingTracks.ToString();
        ClearSubtitle.IsEnabled = _cues.Count != 0 || _loading != null;
        Earlier.IsEnabled = Later.IsEnabled = _cues.Count != 0;
        ResetDelay.Header = Lang.Current.Delay.ToString(_delay.TotalSeconds.ToString("+0.0;-0.0;0.0"));
        ResetDelay.IsEnabled = _delay != TimeSpan.Zero;
    }

    private async void OnReadTracksAsync(object sender, RoutedEventArgs e)
    {
        if (!Ready || _readingTracks != null || LocalSource is not { } path)
        {
            return;
        }

        using var reading = new CancellationTokenSource();
        _readingTracks = reading;
        try
        {
            RefreshSubtitleMenu();
            var tracks = await EmbeddedSubtitleReader.LoadAsync(path, reading.Token);
            if (reading.IsCancellationRequested || !Ready)
            {
                return;
            }

            RemoveTracks();
            Embedded.Items.Add(new Separator());
            if (tracks.Count == 0)
            {
                Embedded.Items.Add(new MenuItem { Header = Lang.Current.NoTracks.ToString(), IsEnabled = false });
            }

            int number = 0;
            foreach (var track in tracks)
            {
                string name = string.IsNullOrWhiteSpace
                    (track.Language)
                    ? track.Name
                    : $"{track.Name} ({track.Language})";
                var item = new MenuItem { Header = Lang.Current.Track.ToString(++number, name), Tag = track };
                item.Click += OnSelectTrack;
                Embedded.Items.Add(item);
            }

            ClearSubtitleNotice();
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            Trace.WriteLine($"[MediaFoundationDemo][CancelTracks] Path={path}");
        }
        catch (Exception error)
        {
            if (!reading.IsCancellationRequested)
            {
                SubtitleError("ReadTracks", error);
            }
            else
            {
                Log("ReadTracks", error);
            }
        }
        finally
        {
            if (_readingTracks == reading)
            {
                _readingTracks = null;
                RefreshSubtitleMenu();
            }
        }
    }

    private void RemoveTracks()
    {
        while (Embedded.Items.Count > 1)
        {
            Embedded.Items.RemoveAt(Embedded.Items.Count - 1);
        }
    }

    private void OnSelectTrack(object sender, RoutedEventArgs e)
    {
        if (!Ready || sender is not MenuItem { Tag: SubtitleTrack track } item || !Embedded.Items.Contains(item))
        {
            return;
        }

        _loading?.Cancel();
        Trace.WriteLine
            ($"[MediaFoundationDemo][SelectTrack] Source={_source} Name={track.Name} Language={track.Language}");
        SetCaptions(track.Cues);
    }

    private async void OnLoadSubtitleAsync(object sender, RoutedEventArgs e)
    {
        if (!Ready || _loading != null)
        {
            return;
        }

        using var loading = new CancellationTokenSource();
        _loading = loading;
        var token = loading.Token;
        try
        {
            var dialog = new OpenFileDialog { Title = Lang.Current.LoadSubtitle, Filter = Lang.Current.SubtitleFilter };
            if (dialog.ShowDialog(this) != true || token.IsCancellationRequested)
            {
                return;
            }

            string path = dialog.FileName;
            Trace.WriteLine($"[MediaFoundationDemo][LoadSubtitle] Path={path}");
            var cues = await SubtitleReader.LoadAsync(path, token);
            if (token.IsCancellationRequested || !Ready)
            {
                return;
            }

            if (cues.Count == 0)
            {
                throw new InvalidDataException(Lang.Current.SubtitleInvalid);
            }

            SetCaptions(cues);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Trace.WriteLine("[MediaFoundationDemo][CancelSubtitle]");
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                SubtitleError("LoadSubtitle", error);
            }
            else
            {
                Log("LoadSubtitle", error);
            }
        }
        finally
        {
            if (_loading == loading)
            {
                _loading = null;
                RefreshSubtitleMenu();
            }
        }
    }

    private void SubtitleError(string action, Exception error)
    {
        Log(action, error);
        Notice.Text = _subtitleNotice = Lang.Current.SubtitleFailure.ToString(error.Message);
    }

    private void ClearSubtitleNotice()
    {
        if (Notice.Text == _subtitleNotice)
        {
            Notice.Text = string.Empty;
        }

        _subtitleNotice = null;
    }

    private void SetCaptions(IReadOnlyList<Cue> cues)
    {
        var ends = new TimeSpan[cues.Count];
        for (int i = 0; i < cues.Count; i++)
        {
            ends[i] = i > 0 && ends[i - 1] > cues[i].End ? ends[i - 1] : cues[i].End;
        }

        var previous = (_cues, _delay, _latestEnds);
        _latestEnds = ends;
        _captionStart = _captionEnd = TimeSpan.Zero;
        _cues = cues;
        _delay = TimeSpan.Zero;
        ClearSubtitleNotice();
        if (!UpdateCaption())
        {
            (_cues, _delay, _latestEnds) = previous;
            _captionStart = _captionEnd = TimeSpan.Zero;
            UpdateCaption();
        }
    }

    private void ClearCaptions()
    {
        _readingTracks?.Cancel();
        _readingTracks = null;
        RemoveTracks();
        TurnOffCaptions();
    }

    private void OnClearSubtitle(object sender, RoutedEventArgs e) => TurnOffCaptions();

    private void TurnOffCaptions()
    {
        ClearSubtitleNotice();
        _loading?.Cancel();
        _loading = null;
        _cues = [];
        _latestEnds = [];
        _captionText = string.Empty;
        _delay = TimeSpan.Zero;
        Overlay.IsOpen = false;
        Caption.Text = string.Empty;
    }

    private void OnDelay(object sender, RoutedEventArgs e)
    {
        _delay = sender == ResetDelay
            ? TimeSpan.Zero
            : _delay + TimeSpan.FromMilliseconds(sender == Earlier ? -500 : 500);
        UpdateCaption();
    }

    private string CaptionAt(TimeSpan position)
    {
        if (position >= _captionStart && position < _captionEnd)
        {
            return _captionText;
        }

        int left = 0, right = _cues.Count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (_cues[middle].Start <= position)
            {
                left = middle + 1;
            }
            else
            {
                right = middle;
            }
        }

        // 重叠字幕按开始时间排列；直到下个开始或结束点，显示内容不变。
        var next = left < _cues.Count ? _cues[left].Start : TimeSpan.MaxValue;
        int first = left;
        while (first > 0 && _latestEnds[first - 1] > position)
        {
            first--;
        }

        string text = string.Empty;
        System.Text.StringBuilder? lines = null;
        for (int i = first; i < left; i++)
        {
            var cue = _cues[i];
            if (cue.End <= position)
            {
                continue;
            }

            if (cue.End < next)
            {
                next = cue.End;
            }

            if (text.Length == 0)
            {
                text = cue.Text;
            }
            else
            {
                (lines ??= new System.Text.StringBuilder(text)).Append('\n').Append(cue.Text);
            }
        }

        _captionStart = position;
        _captionEnd = next;
        return _captionText = lines?.ToString() ?? text;
    }

    private bool UpdateCaption()
    {
        if (_cues.Count == 0)
        {
            return true;
        }

        try
        {
            string text = CaptionAt(_position - _delay);
            bool visible = text.Length != 0 && IsActive && WindowState != WindowState.Minimized &&
                           _state is Playback.Playing or Playback.Paused;
            if (!visible)
            {
                Overlay.IsOpen = false;
            }
            else if (!Overlay.IsOpen || Caption.Text != text)
            {
                Caption.Text = text;
                Overlay.IsOpen = true;
                PositionCaption();
            }

            return true;
        }
        catch (Exception error)
        {
            if (_subtitleNotice == null)
            {
                SubtitleError("ShowSubtitle", error);
            }

            return false;
        }
    }

    private void OnCaptionSizeChanged(object sender, SizeChangedEventArgs e) => PositionCaption();

    private void PositionCaption()
    {
        if (!Overlay.IsOpen)
        {
            return;
        }

        double height = Video.ActualHeight;
        Caption.FontSize = Math.Clamp(height / 22, 16, 40);
        CaptionBox.MaxWidth = Video.ActualWidth * .94;
        CaptionBox.MaxHeight = height * .9;
        double left = (Video.ActualWidth - CaptionBox.ActualWidth) / 2;
        // Popup 不会随宿主窗口平移自动更新屏幕坐标。
        if (Overlay.HorizontalOffset == left)
        {
            Overlay.HorizontalOffset = left + 1;
        }

        Overlay.HorizontalOffset = left;
        Overlay.VerticalOffset = Math.Max(0, height - CaptionBox.ActualHeight - Math.Max(12, height * .04));
    }

    private void OnMore(object sender, RoutedEventArgs e) => Attempt
    (
        "More", () =>
        {
            More.ContextMenu.PlacementTarget = More;
            More.ContextMenu.IsOpen = true;
        }
    );

    private void StartLog()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Directory.CreateDirectory(Path.Combine(root, "MediaFoundationDemo"));
        _log = new SessionLog
            (Path.Combine(folder.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log"));
        Trace.Listeners.Add(_log);
        Trace.WriteLine($"[MediaFoundationDemo][Start] Renderer={_renderer} Log={_log.FileName}");
    }

    private void OnRevealLog(object sender, RoutedEventArgs e) => Attempt
    (
        "RevealLog", () =>
        {
            if (_log == null || !File.Exists(_log.FileName))
            {
                throw new FileNotFoundException(Lang.Current.NoLog);
            }

            _log.Flush();
            string args = sender == Feedback
                ? $"/select,\"{_log.FileName}\""
                : $"\"{Path.GetDirectoryName(_log.FileName)}\"";
            string explorer = Path.Combine
                (Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var process = Process.Start(new ProcessStartInfo(explorer, args) { UseShellExecute = false });
        }
    );

    private void OnCopy(object sender, RoutedEventArgs e) => Attempt
    (
        "CopyDiagnostics", () =>
            Clipboard.SetText
            (
                $"{Lang.Current.Privacy}\n{_renderer} ScalingMode={ImagePlayer.ScalingMode}\n{_imageFailure}\n{Environment.OSVersion} .NET {Environment.Version}\n{_source}\n{_state} {Time.Text}\n{Status.Text}\n{Notice.Text}\n{_log?.FileName}"
            )
    );
}
