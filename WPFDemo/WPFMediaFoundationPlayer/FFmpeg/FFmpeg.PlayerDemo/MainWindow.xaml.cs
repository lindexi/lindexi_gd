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
    private bool _contentReady;
    private TimeSpan _seekDuration;
    private string? _path;
    private string? _sourceId;
    private Slider? _progress;
    private bool _updatingProgress;
    private bool _scrubbing;
    private (WindowStyle Style, ResizeMode Resize, WindowState State)? _previousWindow;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool HasSession => _state is PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Ended;
    public bool IsPlaying => _state == PlaybackState.Playing;
    public bool CanSeek => HasSession && _seekDuration > TimeSpan.Zero;
    public bool IsMuted => Player.IsMuted;
    public bool IsLooping { get; private set; }
    public bool IsFullscreen => _previousWindow.HasValue;
    public bool HasError => _state == PlaybackState.Failed;
    public string StatusText { get; private set; } = string.Empty;
    public string TimeText { get; private set; } = $"00:00:00 / {Strings.Current.UnknownDuration}";

    public double Volume
    {
        get => Player.Volume;
        set
        {
            if (Player.Volume == value) return;
            RunPlaybackAction("Playback.Volume", () => Player.Volume = value, FormattableString.Invariant($"value={value:R}"));
            NotifyPropertyChanged();
        }
    }

    public double PlaybackRate
    {
        get => Player.PlaybackRate;
        set
        {
            if (Player.PlaybackRate == value) return;
            RunPlaybackAction("Playback.Rate", () => Player.PlaybackRate = value, FormattableString.Invariant($"value={value:R}"));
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

        Player.FirstFramePresented += (_, _) =>
        {
            _firstFrameSeen = true;
            LogAction("Playback.FirstFrame", Player.IsSoftwareRendering ? "renderer=software/WPF" : "renderer=D3D11VA/DXGI");
            SetStatus(string.Empty);
        };
        Player.Failed += (_, error) => ReportFailure("Playback.Backend", error);
        Player.PlaybackEnded += OnPlaybackEnded;
        _progressTimer.Tick += (_, _) => UpdateProgress();
    }

    private void OpenPath(string path, string origin)
    {
        CancelSubtitleLoad();
        _scrubbing = false;
        _seekDuration = TimeSpan.Zero;
        ShowToolNotice(null);
        if (!string.Equals(_path, path, StringComparison.Ordinal)) SetSubtitle(null);
        _path = path;
        _sourceId = ManagedDiagnostics.RegisterSource(path);
        _firstFrameSeen = false;
        if (RunPlaybackAction("Playback.Open", () => Player.Play(path), $"origin={origin}"))
        {
            LogAction("Playback.Opened", Player.HasVideo ? "rendererPolicy=D3D11VA/software-fallback" : "renderer=audio-only/WASAPI");
            SetPlaybackState(PlaybackState.Playing, Player.HasVideo && !_firstFrameSeen ? Strings.Opening : string.Empty);
            RememberMedia(path);
        }
    }

    /// <inheritdoc />
    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_contentReady || _closing) return;
        _contentReady = true;
        RunToolAction("Window.AttachTools", () =>
        {
            Surface.ApplyTemplate();
            if (Surface.Template?.FindName("PART_Progress", Surface) is Slider progress)
            {
                _progress = progress;
                progress.IsMoveToPointEnabled = true;
                progress.ValueChanged += OnProgressChanged;
                progress.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnScrubStarted));
                progress.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnScrubCompleted));
            }
            AttachToolbarMenus();
        });
        ManagedDiagnostics.Write("Window.Ready");
        if (!string.IsNullOrWhiteSpace(_initialSource)) OpenPath(_initialSource, "startup");
    }

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        LogAction("Window.Close");
        _closing = true;
        _progressTimer.Stop();
        try
        {
            CancelSubtitleLoad();
            Player.Dispose();
        }
        finally { base.OnClosed(e); }
    }

    private void Bind(RoutedCommand command, Action action, Func<bool>? canExecute = null)
    {
        CommandBindings.Add(new CommandBinding(command, (_, _) => action(),
            (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));
    }

    private void OpenFile()
    {
        LogAction("Media.OpenDialog");
        string path;
        try
        {
            var dialog = new OpenFileDialog { Title = Strings.Current.OpenFileTitle, Filter = Strings.Filter, AddExtension = false };
            if (dialog.ShowDialog(this) != true)
            {
                LogAction("Media.OpenDialog.Cancelled");
                return;
            }
            path = dialog.FileName;
        }
        catch (Exception error) when (IsFileOperationError(error))
        {
            ManagedDiagnostics.Record("Media.OpenDialog", error);
            ShowToolNotice(Strings.Current.MediaOpenFailed);
            return;
        }

        OpenPath(path, "dialog");
    }

    private void PlayPause()
    {
        if (_path is not { } path) return;
        if (!HasSession)
        {
            OpenPath(path, "play-button");
            return;
        }

        if (IsPlaying)
        {
            if (RunPlaybackAction("Playback.Pause", Player.Pause)) SetPlaybackState(PlaybackState.Paused);
        }
        else if (RunPlaybackAction("Playback.Resume", Player.Resume))
        {
            SetPlaybackState(PlaybackState.Playing);
        }
    }

    private void StopPlayback()
    {
        if (!RunPlaybackAction("Playback.Stop", Player.Stop)) return;
        CancelSubtitleLoad();
        SetPlaybackState(PlaybackState.Stopped);
    }

    private void ToggleMute()
    {
        bool muted = !Player.IsMuted;
        RunPlaybackAction("Playback.Mute", () => Player.IsMuted = muted, $"muted={muted}");
        NotifyPropertyChanged(nameof(IsMuted));
    }

    private void ToggleLoop()
    {
        IsLooping = !IsLooping;
        LogAction("Playback.Loop", $"enabled={IsLooping}");
        NotifyPropertyChanged(nameof(IsLooping));
    }

    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        LogAction("Playback.Ended");
        if (IsLooping)
        {
            if (RunPlaybackAction("Playback.Repeat", Player.Resume)) SetPlaybackState(PlaybackState.Playing);
        }
        else
        {
            SetPlaybackState(PlaybackState.Ended, Strings.Ended);
        }
    }

    private void SetPlaybackState(PlaybackState state, string status = "")
    {
        _state = state;
        LogAction("Playback.State");
        if (IsPlaying) _progressTimer.Start();
        else _progressTimer.Stop();
        if (!HasSession)
        {
            _seekDuration = TimeSpan.Zero;
            _scrubbing = false;
        }
        NotifyPropertyChanged(nameof(HasSession));
        NotifyPropertyChanged(nameof(ShowCaptions));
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
        AnnounceNotice("Status", status);
    }

    private void AnnounceNotice(string part, string text)
    {
        if (text.Length == 0) return;
        RunToolAction("Window.StatusAnnouncement", () =>
        {
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged) &&
                Surface.Template?.FindName(part, Surface) is TextBlock element)
                UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }

    private void UpdateProgress()
    {
        TimeSpan position = HasSession ? Player.Position : TimeSpan.Zero;
        TimeSpan reported = HasSession ? Player.Duration : TimeSpan.Zero;
        // The backend also reports elapsed time as a lower bound when duration metadata is missing.
        TimeSpan duration = reported > position || _state == PlaybackState.Ended ? reported
            : position <= _seekDuration ? _seekDuration : TimeSpan.Zero;
        if (duration != _seekDuration)
        {
            _seekDuration = duration;
            NotifyPropertyChanged(nameof(CanSeek));
        }
        if (!CanSeek) _scrubbing = false;
        UpdateCaption(position);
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
                    progress.Value = CanSeek ? position.TotalSeconds : 0;
                }
                finally { _updatingProgress = false; }
            }
        }

        string time = $"{Format(position)} / {(duration > TimeSpan.Zero ? Format(duration) : Strings.Current.UnknownDuration.ToString())}";
        if (TimeText == time) return;
        TimeText = time;
        NotifyPropertyChanged(nameof(TimeText));
    }

    private static string Format(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    private void Seek(double seconds)
    {
        if (!HasSession || !double.IsFinite(seconds)) return;
        double maximum = (TimeSpan.MaxValue - TimeSpan.FromMinutes(1)).TotalSeconds;
        if (CanSeek) maximum = Math.Min(maximum, _seekDuration.TotalSeconds);
        TimeSpan target = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, maximum));
        TimeSpan previous = Player.Position;
        if (target != previous && !RunPlaybackAction("Playback.Seek", () => Player.Seek(target), $"target={target:c}")) return;
        // A declined seek retains the old streams and position; keep the ended state in that case.
        if (_state == PlaybackState.Ended && Player.Position != previous) SetPlaybackState(PlaybackState.Paused);
        else UpdateProgress();
    }

    private void OnProgressChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingProgress || !CanSeek) return;
        if (_scrubbing) UpdateProgress();
        else Seek(e.NewValue);
    }

    private void OnScrubStarted(object sender, DragStartedEventArgs e)
    {
        if (!CanSeek) return;
        _scrubbing = true;
        LogAction("Playback.Scrub.Start");
    }

    private void OnScrubCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_scrubbing || _progress is not { } progress) return;
        _scrubbing = false;
        if (e.Canceled)
        {
            LogAction("Playback.Scrub.Cancelled");
            UpdateProgress();
        }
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

        LogAction("Window.Fullscreen", $"enabled={IsFullscreen}");
        NotifyPropertyChanged(nameof(IsFullscreen));
    }

    /// <inheritdoc />
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None) return;
        var focused = e.OriginalSource;
        if (Surface.Template?.FindName("Rate", Surface) is ComboBox rate &&
            (rate.IsKeyboardFocusWithin || rate.IsDropDownOpen)) return;

        Action? action = e.Key switch
        {
            Key.Escape when _scrubbing && _progress?.Template?.FindName("PART_Track", _progress)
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
        e.Effects = ReadFileDrop(e, data => data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
            ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnMediaDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if ((e.AllowedEffects & DragDropEffects.Copy) != 0 && ReadFileDrop(e, data =>
                (data.GetData(DataFormats.FileDrop, autoConvert: false) as string[])?
                    .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))) is { } path)
        {
            e.Effects = DragDropEffects.Copy;
            OpenPath(path, "drop");
        }
        else LogAction("Media.Drop.Rejected");
    }

    private static T? ReadFileDrop<T>(DragEventArgs e, Func<IDataObject, T> read)
    {
        try { return read(e.Data); }
        catch (Exception error) when (IsFileOperationError(error) || error is Win32Exception)
        {
            ManagedDiagnostics.Record("Media.DropData", error);
            return default;
        }
    }

    private string PlaybackContext() =>
        $"source={_sourceId ?? "none"} state={_state} position={Player.Position:c} duration={Player.Duration:c} " +
        $"audio={Player.HasAudio} video={Player.HasVideo} firstFrame={_firstFrameSeen} software={Player.IsSoftwareRendering}";

    private void LogAction(string operation, string? detail = null) =>
        ManagedDiagnostics.Write($"{operation} {detail} {PlaybackContext()}");

    private bool RunPlaybackAction(string operation, Action action, string? detail = null)
    {
        LogAction(operation, detail);
        try { action(); }
        catch (Exception error) when (IsPlaybackError(error))
        {
            ReportFailure(operation, error, detail);
            return false;
        }
        return true;
    }

    private void ReportFailure(string operation, Exception error, string? detail = null)
    {
        ManagedDiagnostics.Record(operation, error, $"{detail} {PlaybackContext()}");
        try { Player.Stop(); }
        catch (Exception cleanupError)
        {
            ManagedDiagnostics.Record("Playback.RecoveryStop", cleanupError);
            throw;
        }

        CancelSubtitleLoad();
        _lastFailureType = error.GetType().Name;
        SetPlaybackState(PlaybackState.Failed, Strings.Current.PlaybackFailed);
    }

    internal static bool IsPlaybackError(Exception error) => error switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsPlaybackError),
        _ => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or DllNotFoundException or BadImageFormatException or
            EntryPointNotFoundException or Win32Exception or ExternalException
    };

    private void NotifyPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
