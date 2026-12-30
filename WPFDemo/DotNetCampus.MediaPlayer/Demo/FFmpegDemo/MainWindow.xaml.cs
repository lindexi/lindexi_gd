using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FFmpegDemo;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private enum State { Empty, Opening, Playing, Paused, Ended, Stopped, Failed }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly List<string> _recent = [];
    private State _state;
    private string? _source;
    private Exception? _failure;
    private bool _presented;
    private bool _closed;
    private Slider? _timeline;
    private bool _updating;
    private bool _dragging;
    private TimeSpan _duration;
    private long _displaySecond = -1;
    private (WindowStyle Style, ResizeMode Resize, WindowState State)? _restore;

    public event PropertyChangedEventHandler? PropertyChanged;
    public object Text => Lang.Current;
    public bool HasSession => _state is State.Playing or State.Paused or State.Ended;
    public bool IsPlaying => _state == State.Playing;
    public bool HasError => _state == State.Failed;
    public bool CanSeek => HasSession && _duration > TimeSpan.Zero;
    public bool IsMuted => Player.IsMuted;
    public bool IsLooping { get; private set; }
    public bool IsFullscreen => _restore.HasValue;
    public string TimeText { get; private set; } = $"00:00:00 / {Lang.Current.UnknownDuration}";
    public string ToolNotice { get; private set; } = string.Empty;
    public string StatusText => _state switch
    {
        State.Failed => Lang.Current.PlaybackFailed,
        State.Ended => Lang.Current.Ended,
        State.Opening => Lang.Current.Opening,
        State.Playing or State.Paused when Player.HasVideo && !_presented => Lang.Current.Opening,
        _ => string.Empty
    };

    public double Volume
    {
        get => Player.Volume;
        set
        {
            if (value == Volume) return;
            Attempt("Volume", () => Player.Volume = value);
            Changed(nameof(Volume));
        }
    }

    public double PlaybackRate
    {
        get => Player.PlaybackRate;
        set
        {
            if (value == PlaybackRate) return;
            Attempt("PlaybackRate", () => Player.PlaybackRate = value);
            Changed(nameof(PlaybackRate));
        }
    }

    /// <summary>配置本地 FFmpeg 并连接播放事件。</summary>
    public MainWindow()
    {
        FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        InitializeComponent();
        DataContext = this;
        StartLog();
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, (_, _) => Browse()));
        CommandBindings.Add(new CommandBinding(MediaCommands.TogglePlayPause, (_, _) => TogglePlay(),
            (_, e) => e.CanExecute = _source != null && _state != State.Opening));
        CommandBindings.Add(new CommandBinding(MediaCommands.Stop, (_, _) => Stop(),
            (_, e) => e.CanExecute = HasSession || _state == State.Opening));
        CommandBindings.Add(new CommandBinding(MediaCommands.MuteVolume, (_, _) => ToggleMute()));
        Player.Opened += (_, _) => OnOpened();
        Player.FirstFramePresented += (_, _) =>
        {
            _presented = true;
            Changed(nameof(StatusText));
            Trace.WriteLine($"[FFmpegDemo][FirstFrame] Source={_source} IsHardwareDecoding={Player.IsHardwareDecoding} IsSoftwareRendering={Player.IsSoftwareRendering}");
        };
        Player.Ended += (_, _) =>
        {
            SetState(State.Ended);
            if (IsLooping) TogglePlay();
        };
        Player.Warning += (_, error) => Report("Warning", error);
        Player.Failed += (_, error) => Report("Failed", error, fatal: true);
        _timer.Tick += (_, _) => Refresh();
    }

    private void OnPlayerLoaded(object sender, RoutedEventArgs e)
    {
        Player.Loaded -= OnPlayerLoaded;
        _timeline = Part<Slider>("PART_Progress");
        _timeline.ValueChanged += (_, change) =>
        {
            if (_updating || !CanSeek) return;
            if (_dragging) Refresh();
            else Seek(change.NewValue);
        };
        _timeline.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _dragging = CanSeek));
        _timeline.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, drag) =>
        {
            if (!_dragging) return;
            _dragging = false;
            if (drag.Canceled) Refresh();
            else Seek(_timeline.Value);
        }));
        Part<Button>("Fullscreen").Click += (_, _) => ToggleFullscreen();
        Part<Button>("Loop").Click += (_, _) =>
        {
            IsLooping = !IsLooping;
            Changed(nameof(IsLooping));
            Trace.WriteLine($"[FFmpegDemo][Loop] Enabled={IsLooping}");
        };
        Part<Button>("More").Click += (_, _) => Attempt("More", ShowMore);
        Part<Button>("Subtitles").Click += (_, _) => Attempt("Subtitles", ShowSubtitles);
        Part<Button>("Feedback").Click += (_, _) => RevealLog(true);
        if (Environment.GetCommandLineArgs() is [_, var path, ..]) Open(path);
    }

    private T Part<T>(string name) where T : FrameworkElement => (T)Surface.Template.FindName(name, Surface);

    private void Browse() => Attempt("Browse", () =>
    {
        var dialog = new OpenFileDialog { Title = Lang.Current.OpenFileTitle, Filter = Lang.Current.Filter, AddExtension = false };
        if (dialog.ShowDialog(this) == true) Open(dialog.FileName);
    }, Lang.Current.MediaOpenFailed);

    private void OnDragFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            if (e.RoutedEvent == DragDrop.PreviewDropEvent)
            {
                if (e.Data.GetData(DataFormats.FileDrop, false) is not string[] paths ||
                    paths.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) is not { } path) return;
                Open(path);
            }
            e.Effects = DragDropEffects.Copy;
        }
        catch (Exception error) { Report("Drop", error, Lang.Current.MediaOpenFailed); }
    }

    private void Open(string path)
    {
        if (_closed || string.IsNullOrWhiteSpace(path)) return;
        CancelLoad();
        Notice(string.Empty);
        _tracks = [];
        if (_source != path) SetCaptions([]);
        _source = path;
        _presented = false;
        SetState(State.Opening);
        Trace.WriteLine($"[FFmpegDemo][Open] Source={path}");
        Attempt("Open", () => Player.Open(path), fatal: true);
    }

    private void OnOpened()
    {
        if (_closed || _state != State.Opening || _source is not { } path) return;
        if (!Attempt("Play", Player.Play, fatal: true)) return;
        SetState(State.Playing);
        Attempt("Recent", () =>
        {
            var fullPath = Path.GetFullPath(path);
            _recent.Remove(fullPath);
            _recent.Insert(0, fullPath);
            if (_recent.Count > 5) _recent.RemoveAt(5);
        });
    }

    private void TogglePlay()
    {
        if (_source == null || _state == State.Opening) return;
        if (!HasSession) Open(_source);
        else if (IsPlaying)
        {
            if (Attempt("Pause", Player.Pause)) SetState(State.Paused);
        }
        else if (Attempt("Play", Player.Play)) SetState(State.Playing);
    }

    private void Stop()
    {
        if (!Attempt("Stop", Player.Close)) return;
        CancelLoad();
        SetState(State.Stopped);
    }

    private void ToggleMute()
    {
        Attempt("Mute", () => Player.IsMuted = !Player.IsMuted);
        Changed(nameof(IsMuted));
    }

    private void SetState(State state)
    {
        _state = state;
        Trace.WriteLine($"[FFmpegDemo][State] State={state} Source={_source}");
        _timer.IsEnabled = IsPlaying;
        if (!HasSession) _dragging = false;
        Refresh();
        Changed(string.Empty);
        Announce("Status", StatusText);
        CommandManager.InvalidateRequerySuggested();
    }

    private void Seek(double seconds)
    {
        if (!HasSession || !double.IsFinite(seconds)) return;
        double limit = CanSeek ? _duration.TotalSeconds : TimeSpan.MaxValue.TotalSeconds - 1;
        var target = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, limit));
        if (target != Player.Position && Attempt("Seek", () => Player.Seek(target)) && _state == State.Ended)
            SetState(State.Paused);
        else Refresh();
    }

    private void Refresh()
    {
        var position = HasSession ? Player.Position : TimeSpan.Zero;
        var duration = HasSession ? Player.Duration.GetValueOrDefault() : TimeSpan.Zero;
        if (duration != _duration)
        {
            _duration = duration;
            _displaySecond = -1;
            Changed(nameof(CanSeek));
        }
        UpdateCaption(position);
        if (_timeline is { } slider)
        {
            if (_dragging) position = TimeSpan.FromSeconds(slider.Value);
            else
            {
                _updating = true;
                try
                {
                    slider.Maximum = CanSeek ? duration.TotalSeconds : 1;
                    slider.Value = CanSeek ? position.TotalSeconds : 0;
                }
                finally { _updating = false; }
            }
        }
        long second = position.Ticks / TimeSpan.TicksPerSecond;
        if (_displaySecond == second) return;
        _displaySecond = second;
        string total = CanSeek ? Format(duration) : Lang.Current.UnknownDuration;
        TimeText = $"{Format(position)} / {total}";
        Changed(nameof(TimeText));
    }

    private static string Format(TimeSpan value) => $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";

    private void ToggleFullscreen() => Attempt("Fullscreen", () =>
    {
        var previous = _restore;
        _restore ??= (WindowStyle, ResizeMode, WindowState);
        WindowState = WindowState.Normal;
        WindowStyle = previous?.Style ?? WindowStyle.None;
        ResizeMode = previous?.Resize ?? ResizeMode.NoResize;
        WindowState = previous?.State ?? WindowState.Maximized;
        if (previous.HasValue) _restore = null;
        Changed(nameof(IsFullscreen));
    });

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || _timeline == null) return;
        var rate = Part<ComboBox>("Rate");
        if (rate.IsKeyboardFocusWithin || rate.IsDropDownOpen) return;
        switch (e.Key)
        {
            case Key.Escape when _dragging && _timeline.Template.FindName("PART_Track", _timeline) is Track { Thumb: { IsDragging: true } thumb }:
                thumb.CancelDrag(); break;
            case Key.Escape when IsFullscreen && !e.IsRepeat:
            case Key.F when !e.IsRepeat: ToggleFullscreen(); break;
            case Key.M when !e.IsRepeat: ToggleMute(); break;
            case Key.Space when !e.IsRepeat && e.OriginalSource is not ButtonBase: TogglePlay(); break;
            case Key.Left or Key.Right when e.OriginalSource is not Slider:
                Seek(Player.Position.TotalSeconds + (e.Key == Key.Left ? -5 : 5)); break;
            case Key.Up or Key.Down when e.OriginalSource is not Slider:
                Volume = Math.Clamp(Volume + (e.Key == Key.Up ? 0.05 : -0.05), 0, 1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Notice(string message)
    {
        if (ToolNotice == message) return;
        ToolNotice = message;
        Changed(nameof(ToolNotice));
        Announce(nameof(ToolNotice), message);
    }

    private void Announce(string part, string message)
    {
        if (message.Length == 0 || _timeline == null || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        try { UIElementAutomationPeer.CreatePeerForElement(Part<TextBlock>(part))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged); }
        catch (Exception error) { Trace.WriteLine($"[FFmpegDemo][Announce] {error}"); }
    }

    private bool Attempt(string action, Action operation, string? notice = null, bool fatal = false)
    {
        try
        {
            operation();
            return true;
        }
        catch (Exception error)
        {
            Report(action, error, notice, fatal);
            return false;
        }
    }

    private void Report(string action, Exception error, string? notice = null, bool fatal = false)
    {
        Trace.WriteLine($"[FFmpegDemo][{action}] Source={_source} Error={error}");
        if (_closed) return;
        if (!fatal) Notice(notice ?? Lang.Current.ActionFailed);
        else
        {
            _failure = error;
            CancelLoad();
            SetState(State.Failed);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _timer.Stop();
        CancelLoad();
        Attempt("Dispose", Player.Dispose);
        EndLog();
        base.OnClosed(e);
    }
}

internal sealed class PlayerTextBlock : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => new CaptionPeer(this);

    private sealed class CaptionPeer(TextBlock block) : TextBlockAutomationPeer(block)
    {
        protected override bool IsControlElementCore() => true;
    }
}
