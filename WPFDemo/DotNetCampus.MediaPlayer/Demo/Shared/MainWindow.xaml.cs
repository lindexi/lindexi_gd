using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MediaPlayerDemo;

public partial class MainWindow : Window
{
    private enum Playback
    {
        Empty,
        Opening,
        Playing,
        Paused,
        Ended,
        Stopped,
        Failed
    }

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Playback _state;
    private string? _source;
    private TimeSpan _position;
    private TimeSpan _duration;
    private long _displaySecond = -1;
    private bool _timeUnavailable;
    private bool _updating;
    private bool _dragging;
    private bool _muted;
    private bool _loop;
    private (WindowStyle Style, ResizeMode Resize, WindowState State)? _restore;
    private bool Ready => _state is Playback.Playing or Playback.Paused or Playback.Ended or Playback.Stopped;

    /// <summary>连接播放视图与窗口控件。</summary>
    public MainWindow()
    {
        InitializeComponent();
        DataContext = Lang.Current;
        Rate.ItemsSource = new double[] { 0.5, 1, 1.5, 2 };
        Rate.SelectedIndex = 1;
        Rate.SelectionChanged += OnRateChanged;
        Volume.ValueChanged += OnVolumeChanged;
        Player.Opened += OnOpened;
        Player.Ended += OnEnded;
        Player.Failed += OnViewFailed;
        Player.Warning += (_, error) => Report("Warning", error);
        ImagePlayer.Opened += OnOpened;
        ImagePlayer.Ended += OnEnded;
        ImagePlayer.Failed += OnViewFailed;
        ImagePlayer.Warning += (_, error) => Report("Warning", error);
        ImagePlayer.FirstFramePresented += OnFirstFrame;
        _clock.Tick += (_, _) =>
        {
            Refresh();
            CheckFirstFrame();
        };
        Video.SizeChanged += (_, _) => PositionCaption();
        LocationChanged += (_, _) => PositionCaption();
        StateChanged += (_, _) =>
        {
            _watchStart = null;
            UpdateCaption();
        };
        Activated += (_, _) => UpdateCaption();
        Deactivated += (_, _) => Overlay.IsOpen = false;
        SetState(Playback.Empty);
        ShowTime(TimeSpan.Zero, TimeSpan.Zero);
        Attempt("StartLog", StartLog);
    }

    private void OnPlayerLoaded(object sender, RoutedEventArgs e)
    {
        Player.Loaded -= OnPlayerLoaded;
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
        {
            source.AddHook(OnWindowMessage);
        }

        if (Environment.GetCommandLineArgs() is [_, var path, ..])
        {
            Open(path);
        }
    }

    private void OnOpenFile(object sender, RoutedEventArgs e) => Attempt
    (
        "SelectFile", () =>
        {
            var dialog = new OpenFileDialog { Title = Lang.Current.OpenFile, Filter = Lang.Current.FileFilter };
            if (dialog.ShowDialog(this) == true)
            {
                Open(dialog.FileName);
            }
        }
    );

    private void OnDragFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false))
            {
                return;
            }

            if (e.RoutedEvent == DragDrop.PreviewDropEvent && e.Data.GetData
                    (DataFormats.FileDrop, false) is string[] { Length: > 0 } paths)
            {
                Open(paths[0]);
            }

            e.Effects = DragDropEffects.Copy;
        }
        catch (Exception error)
        {
            Report("Drop", error);
        }
    }

    private void Open(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        ClearCaptions();
        _source = path;
        _imageFailure = null;
        _resume = (TimeSpan.Zero, Playback.Playing);
        Notice.Text = string.Empty;
        OpenView(false);
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_closed || sender != CurrentView || _state != Playback.Opening)
        {
            return;
        }

        Status.Text = string.Empty;
        SetState(Playback.Paused);
        if (Volume.Value != 1 && !Attempt("Volume", () => SetVolume(Volume.Value)))
        {
            RestoreSetting(() => Volume.Value = 1);
        }

        if (_muted && !Attempt("Mute", () => SetMuted(true)))
        {
            ShowMute(false);
        }

        if (Rate.SelectedIndex != 1 && !Attempt("Rate", () => SetRate((double)Rate.SelectedItem)))
        {
            RestoreSetting(() => Rate.SelectedIndex = 1);
        }

        if (_resume.Position > TimeSpan.Zero)
        {
            try
            {
                SeekView(_resume.Position);
            }
            catch (Exception error)
            {
                if (UsingImage)
                {
                    Fail("RestorePosition", error, keepResume: true);
                    return;
                }

                Report("RestorePosition", error);
                Refresh();
            }
        }
        else
        {
            Refresh();
        }

        SetState(_resume.State == Playback.Playing ? Playback.Paused : _resume.State);
        UpdateCaption();
        if (_resume.State == Playback.Playing)
        {
            StartPlayback();
        }
    }

    private void SetState(Playback state)
    {
        _state = state;
        bool playing = state == Playback.Playing;
        _clock.IsEnabled = playing;
        Play.IsEnabled = Ready || state == Playback.Failed;
        Stop.IsEnabled = Ready;
        Play.ToolTip = playing ? Lang.Current.Pause.ToString() : Lang.Current.Play.ToString();
        PlayIcon.Data = (Geometry)FindResource(playing ? "PauseGlyph" : "PlayGlyph");
        EmptyHint.Visibility = state == Playback.Empty ? Visibility.Visible : Visibility.Collapsed;
        _watchStart = null;
        bool visible = state is not (Playback.Empty or Playback.Failed);
        Player.Visibility = visible && !UsingImage ? Visibility.Visible : Visibility.Hidden;
        ImagePlayer.Visibility = visible && UsingImage ? Visibility.Visible : Visibility.Hidden;
        Timeline.IsEnabled = Ready && _duration > TimeSpan.Zero;
        Trace.WriteLine($"[MediaFoundationDemo][State] State={state} Source={_source}");
    }

    private void OnPlay(object sender, RoutedEventArgs e) => TogglePlay();

    private void TogglePlay()
    {
        if (_state is Playback.Failed or Playback.Empty && _source != null)
        {
            Open(_source);
        }
        else if (_state == Playback.Playing)
        {
            if (!Attempt("Pause", PausePlayback))
            {
                return;
            }

            SetState(Playback.Paused);
            Refresh();
        }
        else if (Ready)
        {
            if (_state == Playback.Ended && Timeline.IsEnabled && !Seek(0))
            {
                return;
            }

            StartPlayback();
        }
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        if (_state == Playback.Playing && !Attempt("Pause", PausePlayback))
        {
            return;
        }

        SetState(Playback.Paused);
        if (!Timeline.IsEnabled || !Seek(0))
        {
            Attempt("Close", CloseView);
            SetState(Playback.Empty);
            Play.IsEnabled = true;
            ShowTime(TimeSpan.Zero, TimeSpan.Zero);
            ClearCaptions();
            return;
        }

        SetState(Playback.Stopped);
        Overlay.IsOpen = false;
    }

    private void OnEnded(object? sender, EventArgs e)
    {
        if (_closed || sender != CurrentView || !Ready)
        {
            return;
        }

        SetState(Playback.Ended);
        Refresh();
        Overlay.IsOpen = false;
        if (_loop)
        {
            TogglePlay();
        }
    }

    private void OnLoop(object sender, RoutedEventArgs e)
    {
        _loop = !_loop;
        Highlight(Loop, _loop);
        if (_loop)
        {
            Loop.SetResourceReference(BorderBrushProperty, "PlayerAccentBrush");
        }
        else
        {
            Loop.ClearValue(BorderBrushProperty);
        }
    }

    private static void Highlight(Button button, bool active)
    {
        if (active)
        {
            button.SetResourceReference(ForegroundProperty, "PlayerAccentBrush");
        }
        else
        {
            button.ClearValue(ForegroundProperty);
        }
    }

    private void OnMute(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        if (!Ready || Attempt("Mute", () => SetMuted(!_muted)))
        {
            ShowMute(!_muted);
        }
    }

    private void ShowMute(bool muted)
    {
        _muted = muted;
        Highlight(Mute, muted);
        MuteIcon.Data = (Geometry)FindResource(muted ? "MutedGlyph" : "SoundGlyph");
        Mute.ToolTip = muted ? Lang.Current.Unmute.ToString() : Lang.Current.Mute.ToString();
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating && Ready && !Attempt("Volume", () => SetVolume(e.NewValue)))
        {
            RestoreSetting(() => Volume.Value = e.OldValue);
        }
    }

    private void OnRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && Ready && Rate.SelectedItem is double rate && !Attempt("Rate", () => SetRate(rate)))
        {
            RestoreSetting(() => Rate.SelectedItem = e.RemovedItems[0]);
        }
    }

    private void RestoreSetting(Action restore)
    {
        _updating = true;
        try
        {
            restore();
        }
        finally
        {
            _updating = false;
        }
    }

    private void Refresh()
    {
        if (!Ready)
        {
            return;
        }

        try
        {
            var position = UsingImage ? ImagePlayer.Position : Player.Position;
            var duration = _duration > TimeSpan.Zero
                ? _duration
                : (UsingImage ? ImagePlayer.Duration : Player.Duration) ?? TimeSpan.Zero;
            ShowTime(position, duration);
            if (_timeUnavailable)
            {
                _timeUnavailable = false;
                _clock.Interval = TimeSpan.FromMilliseconds(100);
            }
        }
        catch (Exception error)
        {
            if (!_timeUnavailable)
            {
                Report("ReadTime", error);
            }

            _timeUnavailable = true;
            _clock.Interval = TimeSpan.FromSeconds(1);
            Overlay.IsOpen = false;
        }
    }

    private void ShowTime(TimeSpan position, TimeSpan duration)
    {
        _position = position;
        bool changed = duration != _duration;
        _duration = duration;
        _updating = true;
        try
        {
            Timeline.IsEnabled = Ready && duration > TimeSpan.Zero;
            if (!_dragging)
            {
                Timeline.Maximum = duration > TimeSpan.Zero ? duration.TotalSeconds : 1;
                Timeline.Value = Timeline.IsEnabled ? position.TotalSeconds : 0;
            }
        }
        finally
        {
            _updating = false;
        }

        long second = position.Ticks / TimeSpan.TicksPerSecond;
        if (changed || _displaySecond != second)
        {
            _displaySecond = second;
            Time.Text =
                $"{(int)position.TotalHours:00}:{position:mm\\:ss} / {(int)duration.TotalHours:00}:{duration:mm\\:ss}";
        }

        UpdateCaption();
    }

    private void SeekView(TimeSpan target)
    {
        _watchStart = null;
        if (UsingImage)
        {
            ImagePlayer.Seek(target);
        }
        else
        {
            Player.Seek(target);
        }
    }

    private bool Seek(double seconds)
    {
        if (!Timeline.IsEnabled)
        {
            return false;
        }

        var target = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Timeline.Maximum));
        try
        {
            SeekView(target);
        }
        catch (Exception error)
        {
            Report("Seek", error);
            Refresh();
            return false;
        }

        if (_state is Playback.Ended or Playback.Stopped)
        {
            SetState(Playback.Paused);
        }

        ShowTime(target, _duration);
        return true;
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating && !_dragging)
        {
            Seek(e.NewValue);
        }
    }

    private void OnTrackDown(object sender, MouseButtonEventArgs e)
    {
        if (Timeline.Template.FindName("PART_Track", Timeline) is not Track track || track.Thumb.IsMouseOver)
        {
            return;
        }

        double value = track.ValueFromPoint(e.GetPosition(track));
        if (!double.IsFinite(value))
        {
            return;
        }

        e.Handled = true;
        Timeline.Focus();
        Timeline.Value = Math.Clamp(value, 0, Timeline.Maximum);
        Timeline.UpdateLayout();
        // 单击轨道定位后仍可继续拖动滑块。
        track.Thumb.RaiseEvent
        (
            new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseDownEvent, Source = track.Thumb
            }
        );
    }

    private void OnDragStarted(object sender, DragStartedEventArgs e) => _dragging = true;

    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        if (e.Canceled)
        {
            Refresh();
        }
        else
        {
            Seek(Timeline.Value);
        }
    }

    private void OnFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen() => Attempt
    (
        "Fullscreen", () =>
        {
            if (_restore is { } previous)
            {
                WindowState = WindowState.Normal;
                WindowStyle = previous.Style;
                ResizeMode = previous.Resize;
                WindowState = previous.State;
                _restore = null;
            }
            else
            {
                _restore = (WindowStyle, ResizeMode, WindowState);
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
            }

            Highlight(Fullscreen, _restore != null);
            FullscreenIcon.Data = (Geometry)FindResource(_restore == null ? "FullGlyph" : "ExitGlyph");
            Fullscreen.ToolTip = _restore == null
                ? Lang.Current.Fullscreen.ToString()
                : Lang.Current.ExitFullscreen.ToString();
            Surface.Focus();
        }
    );

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || Rate.IsDropDownOpen)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape when _dragging:
                if (Timeline.Template.FindName("PART_Track", Timeline) is Track track)
                {
                    track.Thumb.CancelDrag();
                }

                break;
            case Key.Escape when _restore != null:
            case Key.F: ToggleFullscreen(); break;
            case Key.M: ToggleMute(); break;
            case Key.Space when e.OriginalSource is not ButtonBase and not ComboBox: TogglePlay(); break;
            case Key.Left or Key.Right when e.OriginalSource is not Slider and not ComboBox:
                Seek(_position.TotalSeconds + (e.Key == Key.Left ? -5 : 5));
                break;
            case Key.Up or Key.Down when e.OriginalSource is not Slider and not ComboBox:
                Volume.Value = Math.Clamp(Volume.Value + (e.Key == Key.Up ? .05 : -.05), 0, 1);
                break;
            default: return;
        }

        e.Handled = true;
    }

    private void Fail(string action, Exception error, bool keepResume = false)
    {
        if (Ready && !keepResume)
        {
            _resume = (_position, _state);
        }

        if (UsingImage && _imageFailure == null && _source != null)
        {
            _imageFailure = error;
            Log(action, error);
            Notice.Text = Lang.Current.Fallback.ToString(error.Message);
            SwitchRenderer(Renderer.MediaEngineHwnd, ImagePlayer.ScalingMode);
            return;
        }

        if (_imageFailure != null)
        {
            error = new AggregateException(_imageFailure, error);
        }

        SetState(Playback.Failed);
        Overlay.IsOpen = false;
        Status.Text = Lang.Current.Failure.ToString(error.Message);
        Log(action, error);
    }

    private bool Attempt(string action, Action operation)
    {
        try
        {
            operation();
            return true;
        }
        catch (Exception error)
        {
            Report(action, error);
            return false;
        }
    }

    private void Report(string action, Exception error)
    {
        Log(action, error);
        Notice.Text = Lang.Current.Notice.ToString(error.Message);
    }

    private void Log(string action, Exception error) =>
        Trace.WriteLine($"[MediaFoundationDemo][{action}] Source={_source} HResult=0x{error.HResult:X8} {error}");

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _clock.Stop();
        ClearCaptions();
        Attempt("DisposeImage", ImagePlayer.Dispose);
        Attempt("Dispose", ((IDisposable)Player).Dispose);
        if (_log != null)
        {
            Trace.Listeners.Remove(_log);
            Attempt("EndLog", _log.Dispose);
        }

        base.OnClosed(e);
    }
}
