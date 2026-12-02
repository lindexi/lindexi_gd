using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FFmpeg.PlayerDemo;

[SupportedOSPlatform("windows10.0")]
internal partial class MainWindow : Window, INotifyPropertyChanged
{
    public static RoutedCommand PlayPauseCommand { get; } = new(nameof(PlayPauseCommand), typeof(MainWindow));
    public static RoutedCommand LoopCommand { get; } = new(nameof(LoopCommand), typeof(MainWindow));
    public static RoutedCommand FullscreenCommand { get; } = new(nameof(FullscreenCommand), typeof(MainWindow));

    private enum PlaybackState { Empty, Playing, Paused, Stopped, Ended, Failed }

    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private PlaybackState _state;
    private readonly string? _initialSource;
    private string? _path;
    private Slider? _progress;
    private bool _updatingProgress;
    private bool _scrubbing;
    private (WindowStyle Style, ResizeMode Resize, WindowState State)? _previousWindow;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasSession => _state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Ended;
    public bool IsPlaying => _state == PlaybackState.Playing;
    public bool CanSeek => HasSession && Player.Duration > TimeSpan.Zero;
    public bool IsMuted => Player.IsMuted;
    public bool IsLooping { get; private set; }
    public bool IsFullscreen => _previousWindow.HasValue;
    public bool HasError => _state == PlaybackState.Failed;
    public string StatusText { get; private set; } = string.Empty;
    public string TimeText { get; private set; } = "00:00:00 / 00:00:00";

    public double Volume
    {
        get => Player.Volume;
        set
        {
            if (Player.Volume == value) return;
            RunPlaybackAction(() => Player.Volume = value);
            NotifyPropertyChanged();
        }
    }

    internal MainWindow(string? initialSource)
    {
        _initialSource = initialSource;
        InitializeComponent();

        Bind(ApplicationCommands.Open, OpenFile);
        Bind(PlayPauseCommand, PlayPause, () => _path != null);
        Bind(MediaCommands.Stop, StopPlayback, () => HasSession);
        Bind(MediaCommands.MuteVolume, ToggleMute);
        Bind(LoopCommand, ToggleLoop);
        Bind(FullscreenCommand, ToggleFullscreen);

        Player.FirstFramePresented += (_, _) => SetStatus(string.Empty);
        Player.Failed += (_, error) => ReportFailure(error);
        Player.PlaybackEnded += OnPlaybackEnded;
        _progressTimer.Tick += (_, _) => UpdateProgress();
    }

    private void OpenPath(string path)
    {
        _path = path;
        RunPlaybackAction(() =>
        {
            Player.Play(path);
            SetPlaybackState(PlaybackState.Playing, Strings.Opening);
        });
    }

    /// <inheritdoc />
    protected override void OnContentRendered(EventArgs e)
    {
        if (_progress == null)
        {
            Surface.ApplyTemplate();
            _progress = (Slider)Surface.Template.FindName("PART_Progress", Surface);
            _progress.IsMoveToPointEnabled = true;
            _progress.ValueChanged += OnProgressChanged;
            _progress.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnScrubStarted));
            _progress.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnScrubCompleted));
            Surface.Focus();
            UpdateProgress();
            if (_initialSource is { } path) OpenPath(path);
        }

        base.OnContentRendered(e);
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _progressTimer.Stop();
        try { Player.Dispose(); }
        finally { base.OnClosed(e); }
    }

    private void Bind(RoutedCommand command, Action action, Func<bool>? canExecute = null)
    {
        CommandBindings.Add(new CommandBinding(command, (_, _) => action(),
            (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));
    }

    private void OpenFile()
    {
        var dialog = new OpenFileDialog { Filter = Strings.Filter };
        if (dialog.ShowDialog(this) == true) OpenPath(dialog.FileName);
    }

    private void PlayPause()
    {
        if (_path is not { } path) return;
        if (!HasSession)
        {
            OpenPath(path);
            return;
        }

        RunPlaybackAction(() =>
        {
            if (IsPlaying)
            {
                Player.Pause();
                SetPlaybackState(PlaybackState.Paused);
            }
            else
            {
                Player.Resume();
                SetPlaybackState(PlaybackState.Playing);
            }
        });
    }

    private void StopPlayback() => RunPlaybackAction(() =>
    {
        Player.Stop();
        SetPlaybackState(PlaybackState.Stopped);
    });

    private void ToggleMute() => RunPlaybackAction(() =>
    {
        Player.IsMuted = !Player.IsMuted;
        NotifyPropertyChanged(nameof(IsMuted));
    });

    private void ToggleLoop()
    {
        IsLooping = !IsLooping;
        NotifyPropertyChanged(nameof(IsLooping));
    }

    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        if (IsLooping)
        {
            RunPlaybackAction(() =>
            {
                Player.Resume();
                SetPlaybackState(PlaybackState.Playing);
            });
        }
        else
        {
            SetPlaybackState(PlaybackState.Ended, Strings.Ended);
        }
    }

    private void SetPlaybackState(PlaybackState state, string status = "")
    {
        _state = state;
        if (IsPlaying) _progressTimer.Start();
        else _progressTimer.Stop();
        if (!HasSession) _scrubbing = false;
        NotifyPropertyChanged(nameof(HasSession));
        NotifyPropertyChanged(nameof(HasError));
        NotifyPropertyChanged(nameof(IsPlaying));
        NotifyPropertyChanged(nameof(CanSeek));
        SetStatus(status);
        UpdateProgress();
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetStatus(string status)
    {
        if (StatusText == status) return;
        StatusText = status;
        NotifyPropertyChanged(nameof(StatusText));
        if (status.Length != 0 && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged) &&
            Surface.Template.FindName("Status", Surface) is TextBlock text)
        {
            UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void UpdateProgress()
    {
        TimeSpan position = HasSession ? Player.Position : TimeSpan.Zero;
        TimeSpan duration = HasSession ? Player.Duration : TimeSpan.Zero;
        if (_progress is { } progress)
        {
            if (_scrubbing)
            {
                position = TimeSpan.FromSeconds(progress.Value);
            }
            else
            {
                _updatingProgress = true;
                try
                {
                    progress.Maximum = duration > TimeSpan.Zero ? duration.TotalSeconds : 1;
                    progress.Value = position.TotalSeconds;
                }
                finally { _updatingProgress = false; }
            }
        }

        string time = $"{Format(position)} / {Format(duration)}";
        if (TimeText == time) return;
        TimeText = time;
        NotifyPropertyChanged(nameof(TimeText));
    }

    private static string Format(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    private void Seek(double seconds)
    {
        if (!CanSeek) return;
        RunPlaybackAction(() =>
        {
            Player.Seek(TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Player.Duration.TotalSeconds)));
            if (_state == PlaybackState.Ended) SetPlaybackState(PlaybackState.Paused);
            else UpdateProgress();
        });
    }

    private void OnProgressChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingProgress) return;
        if (_scrubbing) UpdateProgress();
        else Seek(e.NewValue);
    }

    private void OnScrubStarted(object sender, DragStartedEventArgs e) => _scrubbing = true;

    private void OnScrubCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_scrubbing || _progress is not { } progress) return;
        _scrubbing = false;
        if (e.Canceled) UpdateProgress();
        else Seek(progress.Value);
    }

    private void ToggleFullscreen()
    {
        if (_previousWindow is { } previous)
        {
            WindowState = WindowState.Normal;
            WindowStyle = previous.Style;
            ResizeMode = previous.Resize;
            WindowState = previous.State;
            _previousWindow = null;
        }
        else
        {
            _previousWindow = (WindowStyle, ResizeMode, WindowState);
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }

        NotifyPropertyChanged(nameof(IsFullscreen));
    }

    /// <inheritdoc />
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        var focused = e.OriginalSource;
        Action? action = e.Key switch
        {
            Key.Escape when _scrubbing && _progress?.Template.FindName("PART_Track", _progress)
                is Track { Thumb: { IsDragging: true } thumb } => thumb.CancelDrag,
            Key.Escape when IsFullscreen && !e.IsRepeat => ToggleFullscreen,
            Key.M when !e.IsRepeat => ToggleMute,
            Key.F when !e.IsRepeat => ToggleFullscreen,
            Key.Space when focused is not ButtonBase && !e.IsRepeat => PlayPause,
            Key.Left when focused is not Slider => () => Seek(Player.Position.TotalSeconds - 5),
            Key.Right when focused is not Slider => () => Seek(Player.Position.TotalSeconds + 5),
            Key.Up when focused is not Slider => () => Volume = Math.Min(1, Volume + 0.05),
            Key.Down when focused is not Slider => () => Volume = Math.Max(0, Volume - 0.05),
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        action();
    }

    private void OnMediaDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GetDroppedFile(e) != null ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnMediaDrop(object sender, DragEventArgs e)
    {
        if (GetDroppedFile(e) is { } path) OpenPath(path);
        e.Handled = true;
    }

    private static string? GetDroppedFile(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
        string.Equals(Path.GetExtension(paths[0]), ".mp4", StringComparison.OrdinalIgnoreCase) ? paths[0] : null;

    private void RunPlaybackAction(Action action)
    {
        try { action(); }
        catch (Exception error) when (IsPlaybackError(error)) { ReportFailure(error); }
    }

    private void ReportFailure(Exception error)
    {
        try { Player.Stop(); }
        catch (Exception cleanupError) when (IsPlaybackError(cleanupError))
        {
            error = new AggregateException(error, cleanupError);
        }

        SetPlaybackState(PlaybackState.Failed, error.Message);
    }

    internal static bool IsPlaybackError(Exception error) => error is IOException or ArgumentException or
        InvalidOperationException or NotSupportedException or DllNotFoundException or BadImageFormatException or
        EntryPointNotFoundException or Win32Exception or ExternalException;

    private void NotifyPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
