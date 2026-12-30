using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DotNetCampus.MediaPlayer.Wpf;
using DotNetCampus.MediaPlayer.WpfFFmpeg;
using Microsoft.Win32;

namespace WpfDemo;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(200) };

    private string? _path;
    private Exception? _fallback;
    private PlaybackEngine _engine;
    private bool _playing;
    private bool _ended;
    private bool _ready;
    private bool _updating;
    private bool _scrubbing;
    private TimeSpan _duration;

    /// <summary>配置本地 FFmpeg 并初始化播放窗口。</summary>
    public MainWindow()
    {
        var (language, mediaPath) = ParseArguments(Environment.GetCommandLineArgs());
        Lang.SetCurrent(language);
        FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        InitializeComponent();
        var text = Lang.Current;
        Title = text.Title.ToString(RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());
        OpenButton.Content = text.Open;
        StopButton.Content = text.Stop;
        MuteBox.Content = text.Mute;
        VolumeSlider.ToolTip = text.Volume;
        VolumeSlider.Value = Player.Volume;
        _poll.Tick += (_, _) => UpdateTimeline();
        ModePicker.ItemsSource = new[] { text.Auto, text.MfOnly, text.FfOnly };
        ModePicker.SelectedIndex = 0;
        if (mediaPath != null)
        {
            Loaded += OnStartupLoaded;
        }

        void OnStartupLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnStartupLoaded;
            string path;
            try
            {
                path = Path.GetFullPath(mediaPath);
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
            {
                Trace.WriteLine($"[WpfDemo][Startup] Path={mediaPath} Error={error}");
                DetailText.Text = mediaPath + Environment.NewLine + error.Message;
                return;
            }

            Open(path, PlaybackEngine.Automatic);
        }
    }

    private static (string Language, string? MediaPath) ParseArguments(string[] args)
    {
        var language = "zh-Hans";
        string? path = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--language")
            {
                if (++i == args.Length)
                {
                    break;
                }

                language = args[i].Equals("en-US", StringComparison.OrdinalIgnoreCase) ? "en" : "zh-Hans";
            }
            else if (!string.IsNullOrWhiteSpace(args[i]))
            {
                path ??= args[i];
            }
        }

        return (language, path);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Lang.Current.Filter };
        try
        {
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or IOException
                                          or UnauthorizedAccessException)
        {
            OnWarning(this, error);
            return;
        }

        _fallback = null;
        Open(dialog.FileName, (PlaybackEngine)ModePicker.SelectedIndex);
    }

    private void Open(string path, PlaybackEngine engine)
    {
        ResetTimeline();
        _path = path;
        _playing = true;
        _engine = engine == PlaybackEngine.Automatic ? PlaybackEngine.MediaFoundation : engine;
        Player.Engine = engine;
        ShowDetail();
        Trace.WriteLine($"[WpfDemo][Open] Path={path} Engine={engine}");
        Player.Open(path);
        if (_path == null)
        {
            return;
        }

        Player.Play();
        if (_path != null)
        {
            Render();
        }
    }

    private void OnFallback(object? sender, Exception error)
    {
        Trace.WriteLine($"[WpfDemo][Fallback] Path={_path} Error={error}");
        _fallback = error;
        _engine = PlaybackEngine.FFmpeg;
        ResetTimeline();
        // 已打开的媒体回退时，组合控件不会再次发送 Opened。
        if (Player.Children is [FFmpegView view])
        {
            view.Opened += OnOpened;
        }

        ShowDetail();
        Render();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_ready)
        {
            return;
        }

        _ready = true;
        if (Player.Children is [FFmpegView view])
        {
            view.FirstFramePresented += OnFirstFrame;
        }

        UpdateTimeline();
        _poll.Start();
        Render();
    }

    private void OnFirstFrame(object? sender, EventArgs e) => Render();

    private void OnEnded(object? sender, EventArgs e)
    {
        _poll.Stop();
        _ended = true;
        _playing = false;
        _scrubbing = false;
        UpdateTimeline();
        Render();
    }

    private void OnFailed(object? sender, Exception error)
    {
        Trace.WriteLine($"[WpfDemo][Failed] Path={_path} Error={error}");
        if (error is AggregateException { InnerExceptions: [var original, var last] } && original == _fallback)
        {
            error = last;
        }

        ShowDetail(error);
        _path = null;
        ResetTimeline();
        Render();
        StatusText.Text = Lang.Current.Failed.ToString(EngineName);
    }

    private void OnWarning(object? sender, Exception error)
    {
        Trace.WriteLine($"[WpfDemo][Warning] Path={_path} Error={error}");
        ShowDetail(error);
    }

    private void ShowDetail(Exception? error = null)
    {
        var detail = _path ?? string.Empty;
        if (_fallback != null)
        {
            detail += Environment.NewLine + Lang.Current.Fallback.ToString(_fallback.Message);
        }

        if (error != null)
        {
            detail += Environment.NewLine + error.Message;
        }

        DetailText.Text = detail;
    }

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (_path == null)
        {
            return;
        }

        if (_ended)
        {
            Open(_path, _engine);
            return;
        }

        _playing = !_playing;
        if (_playing)
        {
            Player.Play();
        }
        else
        {
            Player.Pause();
        }

        if (_path != null)
        {
            Render();
        }
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => Reset();

    private void OnStop(object sender, RoutedEventArgs e) => Reset();

    private void Reset()
    {
        _path = null;
        _fallback = null;
        ResetTimeline();
        ShowDetail();
        Player.Close();
        Render();
    }

    private void OnAudioChanged(object sender, RoutedEventArgs e)
    {
        if (sender == VolumeSlider)
        {
            Player.Volume = VolumeSlider.Value;
        }
        else
        {
            Player.IsMuted = MuteBox.IsChecked == true;
        }
    }

    private void OnSeekEnd(object sender, MouseEventArgs e)
    {
        if (!_scrubbing || PositionSlider.IsMouseCaptureWithin)
        {
            return;
        }

        _scrubbing = false;
        Seek();
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating)
        {
            return;
        }

        _scrubbing = PositionSlider.IsMouseCaptureWithin;
        if (!_scrubbing)
        {
            Seek();
        }
    }

    private void Seek()
    {
        if (!_ready || _ended || _duration <= TimeSpan.Zero)
        {
            return;
        }

        Player.Seek(TimeSpan.FromSeconds(PositionSlider.Value));
    }

    private void ResetTimeline()
    {
        _poll.Stop();
        _ready = _ended = _scrubbing = false;
        _duration = TimeSpan.Zero;
        UpdateTimeline();
    }

    private void UpdateTimeline()
    {
        if (_ready)
        {
            _duration = Player.Duration ?? _duration;
        }

        var position = !_ready ? TimeSpan.Zero : _ended && _duration > TimeSpan.Zero ? _duration : Player.Position;
        _updating = true;
        try
        {
            PositionSlider.IsEnabled = !_ended && _duration > TimeSpan.Zero;
            if (!_scrubbing)
            {
                PositionSlider.Maximum = Math.Max(0, _duration.TotalSeconds);
                PositionSlider.Value = position.TotalSeconds;
            }

            TimelineText.Text = Lang.Current.Timeline.ToString(position.ToString("g"), _duration.ToString("g"));
        }
        finally
        {
            _updating = false;
        }
    }

    private string EngineName => _engine == PlaybackEngine.FFmpeg ? "FFmpeg" : "Media Foundation";

    private void Render()
    {
        var text = Lang.Current;
        PlayButton.IsEnabled = StopButton.IsEnabled = _path != null;
        PlayButton.Content = _path != null && _playing ? text.Pause : text.Play;
        if (_path == null)
        {
            StatusText.Text = text.Ready;
            return;
        }

        _engine = Player.ActiveEngine ?? _engine;
        var status = _ended ? text.Ended :
            !_playing ? text.Paused :
            !_ready ? text.Opening : Player.Children switch
            {
                [FFmpegView { HasVideo: false }] => text.AudioOnly,
                [FFmpegView { Source: null }] => text.WaitingFrame,
                [FFmpegView] => text.FramePresented,
                _ => text.MfRunning
            };
        StatusText.Text = text.BackendStatus.ToString(EngineName, status);
    }

    protected override void OnClosed(EventArgs e)
    {
        _poll.Stop();
        Player.Dispose();
        base.OnClosed(e);
    }
}
