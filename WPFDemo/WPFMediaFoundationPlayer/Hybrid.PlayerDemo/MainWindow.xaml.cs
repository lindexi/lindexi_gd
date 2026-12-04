using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FFmpeg.Wpf;
using MediaFoundation.Core;
using Microsoft.Win32;
using MfPlayer = MediaFoundation.Controls.MediaPlayer;

namespace Hybrid.PlayerDemo;

[SupportedOSPlatform("windows8.0")]
public partial class MainWindow : Window
{
    private enum Mode { Automatic, MediaFoundation, FFmpeg }
    private enum Backend { MediaFoundation, FFmpeg }

    private sealed class Attempt(string path, Mode mode, Backend backend, bool wantsPlay, TimeSpan position)
    {
        internal readonly string Path = path;
        internal readonly Mode Mode = mode;
        internal readonly Backend Backend = backend;
        internal MfPlayer? Mf;
        internal FFmpegPlayerControl? Ff;
        internal Exception? Failure;
        internal bool WantsPlay = wantsPlay;
        internal bool Ready;
        internal bool Ended;
        internal bool FirstFramePresented;
        internal TimeSpan Position = position;
        internal TimeSpan Duration;
        internal PlaybackState MfState;
        internal PlaybackState? MfCommandPending;
        internal bool MfIntentQueued;
    }

    private readonly DispatcherTimer _poll;
    private Attempt? _active;
    private string? _fallbackDetail;
    private bool _initializing = true;
    private bool _closing;
    private bool _cleanupFailed;
    private bool _updatingTimeline;
    private bool _scrubbing;
    private double _volume = 1;
    private bool _muted;

    /// <summary>创建演示窗口和播放控件。</summary>
    public MainWindow()
    {
        InitializeComponent();
        Title = Strings.Get("Title");
        ModePicker.ItemsSource = new[] { Strings.Get("Auto"), Strings.Get("MfOnly"), Strings.Get("FfOnly") };
        ModePicker.SelectedIndex = (int)Mode.Automatic;
        OpenButton.Content = Strings.Get("Open");
        StopButton.Content = Strings.Get("Stop");
        MuteBox.Content = Strings.Get("Mute");
        VolumeSlider.ToolTip = Strings.Get("Volume");
        VolumeSlider.Value = _volume;
        _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _poll.Tick += (_, _) => Poll();
        _initializing = false;
        Render();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Strings.Get("Filter") };
        if (dialog.ShowDialog(this) != true) return;
        if (!Retire()) return;
        _fallbackDetail = null;
        var mode = (Mode)ModePicker.SelectedIndex;
        Start(new Attempt(dialog.FileName, mode, mode == Mode.FFmpeg ? Backend.FFmpeg : Backend.MediaFoundation,
            wantsPlay: true, position: TimeSpan.Zero));
    }

    private void Start(Attempt attempt)
    {
        _active = attempt;
        Render();
        Run(attempt, () =>
        {
            if (attempt.Backend == Backend.MediaFoundation)
            {
                var player = attempt.Mf = new MfPlayer();
                player.MediaOpened += OnMfOpened;
                player.PropertyChanged += OnMfChanged;
                player.Failed += OnMfFailed;
                player.VideoFirstFrameTimedOut += OnMfFirstFrameTimedOut;
                player.PlaybackEnded += OnEnded;
                VideoSlot.Children.Add(player.VideoView);
                player.Volume = _volume;
                player.IsMuted = _muted;
                player.Open(new Uri(attempt.Path, UriKind.Absolute));
            }
            else
            {
                var player = attempt.Ff = new FFmpegPlayerControl();
                player.Failed += OnFfFailed;
                player.FirstFramePresented += OnFfFirstFrame;
                player.PlaybackEnded += OnEnded;
                player.Loaded += OnFfLoaded;
                VideoSlot.Children.Add(player);
            }
        });
    }

    private void OnFfLoaded(object sender, RoutedEventArgs e)
    {
        if (_active is not { Ff: { } player } attempt || !ReferenceEquals(sender, player)) return;
        player.Loaded -= OnFfLoaded;
        // Leave the Loaded event before trying to use the native child window.
        Dispatcher.InvokeAsync(() => Run(attempt, () =>
        {
            player.Volume = _volume;
            player.IsMuted = _muted || !attempt.WantsPlay;
            player.Play(attempt.Path);
            if (!IsCurrent(attempt) || attempt.Ended) return;
            attempt.Ready = true;
            if (!attempt.WantsPlay) player.Pause();
            if (!IsCurrent(attempt)) return;
            attempt.Duration = player.Duration;
            RestoreFfPosition(attempt, player);
            if (IsCurrent(attempt) && !attempt.Ended)
            {
                player.IsMuted = _muted;
                if (IsCurrent(attempt)) _poll.Start();
            }
            Render();
        }), DispatcherPriority.Loaded);
    }

    private void OnMfOpened(object? sender, EventArgs e)
    {
        if (Matches(sender) is not { } attempt) return;
        attempt.Ready = true;
        QueueMfIntent(attempt);
        Render();
    }

    private void OnMfChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (Matches(sender) is not { Mf: { } player } attempt || !player.IsReady) return;
        // MF clears its timeline before raising Failed. Keep the last valid snapshot.
        attempt.Position = player.Position;
        attempt.Duration = player.Duration;
        if (attempt.MfState != player.State)
        {
            attempt.MfState = player.State;
            attempt.MfCommandPending = null;
            if (player.State != PlaybackState.Ended) QueueMfIntent(attempt);
        }
        Render();
    }

    private void QueueMfIntent(Attempt attempt)
    {
        if (!attempt.Ready || attempt.Ended || attempt.MfIntentQueued || attempt.Mf is not { } player) return;
        attempt.MfIntentQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            attempt.MfIntentQueued = false;
            if (attempt.Ended || attempt.MfCommandPending != null) return;
            Run(attempt, () =>
            {
                if (attempt.WantsPlay && player.CanPlay)
                {
                    attempt.MfCommandPending = PlaybackState.Playing;
                    player.Play();
                }
                else if (!attempt.WantsPlay && player.CanPause)
                {
                    attempt.MfCommandPending = PlaybackState.Paused;
                    player.Pause();
                }
            });
        });
    }

    private void OnMfFailed(object? sender, PlaybackFailedEventArgs e)
    {
        if (Matches(sender) is { } attempt) Fail(attempt, e.Error);
    }

    private void OnMfFirstFrameTimedOut(object? sender, string evidence)
    {
        if (Matches(sender) is { } attempt)
            Fail(attempt, new TimeoutException(Strings.Format("MfFrameTimeout", evidence)));
    }

    private void OnFfFailed(object? sender, Exception error)
    {
        if (Matches(sender) is { } attempt) Fail(attempt, error);
    }

    private void OnFfFirstFrame(object? sender, EventArgs e)
    {
        if (Matches(sender) is not { } attempt) return;
        attempt.FirstFramePresented = true;
        Render();
    }

    private void OnEnded(object? sender, EventArgs e)
    {
        if (Matches(sender) is not { } attempt) return;
        attempt.Ended = true;
        attempt.WantsPlay = false;
        if (attempt.Duration > TimeSpan.Zero) attempt.Position = attempt.Duration;
        _poll.Stop();
        Render();
    }

    private Attempt? Matches(object? sender) => _active is { } attempt && IsCurrent(attempt) && sender != null &&
        (ReferenceEquals(sender, attempt.Mf) || ReferenceEquals(sender, attempt.Ff)) ? attempt : null;

    private bool IsCurrent(Attempt attempt) => !_closing && ReferenceEquals(attempt, _active) && attempt.Failure == null;

    private void Run(Attempt attempt, Action action)
    {
        if (!IsCurrent(attempt)) return;
        try { action(); }
        catch (Exception error) when (IsBackendError(error)) { Fail(attempt, error); }
    }

    private static bool IsBackendError(Exception error) => error is IOException or InvalidDataException or ArgumentException or
        InvalidOperationException or NotSupportedException or TimeoutException or ExternalException or
        System.ComponentModel.Win32Exception or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
        or TypeInitializationException;

    private void Fail(Attempt attempt, Exception error)
    {
        if (!IsCurrent(attempt)) return;
        attempt.Failure = error;
        Trace.TraceError("{0}: {1}", attempt.Backend, error);
        // Invalidate the attempt now, but leave the backend callback before destroying it.
        Dispatcher.InvokeAsync(() => CompleteFailure(attempt, error), DispatcherPriority.Normal);
        Render();
    }

    private void CompleteFailure(Attempt attempt, Exception error)
    {
        if (_closing || !ReferenceEquals(_active, attempt)) return;
        if (!Retire()) return;
        if (attempt.Backend == Backend.MediaFoundation && attempt.Mode == Mode.Automatic)
        {
            _fallbackDetail = Strings.Format("Fallback", error.Message);
            Start(new Attempt(attempt.Path, attempt.Mode, Backend.FFmpeg, attempt.WantsPlay, attempt.Position));
            return;
        }

        Render(Strings.Format("Failed", BackendName(attempt.Backend)), error.Message);
    }

    private bool Retire()
    {
        var previous = _active;
        _active = null;
        _poll.Stop();
        _scrubbing = false;
        if (previous == null) return !_cleanupFailed;
        try
        {
            if (previous.Mf is { } mf)
            {
                mf.MediaOpened -= OnMfOpened;
                mf.PropertyChanged -= OnMfChanged;
                mf.Failed -= OnMfFailed;
                mf.VideoFirstFrameTimedOut -= OnMfFirstFrameTimedOut;
                mf.PlaybackEnded -= OnEnded;
                mf.Dispose();
            }
            if (previous.Ff is { } ff)
            {
                ff.Loaded -= OnFfLoaded;
                ff.Failed -= OnFfFailed;
                ff.FirstFramePresented -= OnFfFirstFrame;
                ff.PlaybackEnded -= OnEnded;
                ff.Dispose();
            }
            VideoSlot.Children.Clear();
            return true;
        }
        catch (Exception error) when (IsBackendError(error))
        {
            // Starting a second backend is unsafe if shutdown of the first one failed.
            _cleanupFailed = true;
            Trace.TraceError("{0} cleanup: {1}", previous.Backend, error);
            Render(Strings.Get("CleanupFailed"), error.Message);
            return false;
        }
    }

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (_active is not { } attempt || !IsCurrent(attempt)) return;
        if (attempt.Ended)
        {
            if (Retire()) Start(new Attempt(attempt.Path, attempt.Mode, attempt.Backend, true, TimeSpan.Zero));
            return;
        }

        attempt.WantsPlay = !attempt.WantsPlay;
        QueueMfIntent(attempt);
        if (attempt.Ready && attempt.Ff is { } player)
            Run(attempt, () => { if (attempt.WantsPlay) player.Resume(); else player.Pause(); });
        Render();
    }

    private void OnStop(object sender, RoutedEventArgs e) => Reset();

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing) Reset();
    }

    private void Reset()
    {
        if (!Retire()) return;
        _fallbackDetail = null;
        Render();
    }

    private void OnAudioChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _volume = VolumeSlider.Value;
        _muted = MuteBox.IsChecked == true;
        if (_active is not { } attempt || attempt.Ended) return;
        Run(attempt, () =>
        {
            if (attempt.Mf is { } mf)
            {
                mf.Volume = _volume;
                if (IsCurrent(attempt)) mf.IsMuted = _muted;
            }
            if (attempt.Ready && attempt.Ff is { } ff)
            {
                ff.Volume = _volume;
                if (IsCurrent(attempt)) ff.IsMuted = _muted;
            }
        });
    }

    private void Poll()
    {
        if (_active is not { Ff: { } player } attempt || attempt.Ended) return;
        Run(attempt, () =>
        {
            attempt.Position = player.Position;
            attempt.Duration = player.Duration;
        });
        Render();
    }

    private void RestoreFfPosition(Attempt attempt, FFmpegPlayerControl player)
    {
        if (attempt.Position <= TimeSpan.Zero) return;
        var position = attempt.Duration > TimeSpan.Zero && attempt.Position > attempt.Duration
            ? attempt.Duration : attempt.Position;
        try { player.Seek(position); }
        catch (NotSupportedException error)
        {
            Trace.TraceWarning("FFmpeg position restore: {0}", error);
            _fallbackDetail = Strings.Format("RestoreUnavailable", _fallbackDetail, error.Message);
        }
    }

    private void OnSeekEnd(object sender, MouseEventArgs e)
    {
        if (!_scrubbing || PositionSlider.IsMouseCaptureWithin) return;
        _scrubbing = false;
        if (!_updatingTimeline) Seek();
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || _updatingTimeline) return;
        _scrubbing = PositionSlider.IsMouseCaptureWithin;
        if (!_scrubbing) Seek();
    }

    private void Seek()
    {
        if (_active is not { Ready: true, Ended: false } attempt || attempt.Duration <= TimeSpan.Zero) return;
        var position = TimeSpan.FromSeconds(PositionSlider.Value);
        Run(attempt, () =>
        {
            if (attempt.Mf is { CanSeek: true } mf) mf.Seek(position);
            else if (attempt.Ff is { } ff) ff.Seek(position);
        });
    }

    private void Render(string? status = null, string? detail = null)
    {
        if (_closing || (_cleanupFailed && status == null)) return;
        var attempt = _active;
        bool usable = attempt is { Failure: null };
        PlayButton.IsEnabled = usable;
        StopButton.IsEnabled = attempt != null;
        OpenButton.IsEnabled = ModePicker.IsEnabled = !_cleanupFailed;
        PlayButton.Content = Strings.Get(attempt is { WantsPlay: true, Ended: false } ? "Pause" : "Play");
        StatusText.Text = status ?? (attempt == null ? Strings.Get("Ready") : Strings.Format("BackendStatus",
            BackendName(attempt.Backend), Strings.Get(attempt switch
            {
                { Failure: not null } => "HandlingError",
                { Ended: true } => "Ended",
                { WantsPlay: false } => "Paused",
                { Ready: false } => "Opening",
                { Backend: Backend.MediaFoundation } => "MfRunning",
                { Ff: { HasVideo: false, HasAudio: true } } => "AudioOnly",
                { FirstFramePresented: true } => "FramePresented",
                _ => "WaitingFrame"
            })));
        DetailText.Text = string.Join(Environment.NewLine, new[] { _fallbackDetail, detail }.OfType<string>());
        _updatingTimeline = true;
        try
        {
            PositionSlider.IsEnabled = usable && attempt is { Ready: true, Ended: false } && attempt.Duration > TimeSpan.Zero;
            if (!_scrubbing)
            {
                PositionSlider.Maximum = Math.Max(0, attempt?.Duration.TotalSeconds ?? 0);
                PositionSlider.Value = attempt?.Position.TotalSeconds ?? 0;
            }
            TimelineText.Text = Strings.Format("Timeline", attempt?.Position ?? TimeSpan.Zero, attempt?.Duration ?? TimeSpan.Zero);
        }
        finally { _updatingTimeline = false; }
    }

    private static string BackendName(Backend backend) => backend == Backend.MediaFoundation ? "Media Foundation" : "FFmpeg";

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        Retire();
        base.OnClosed(e);
    }
}
