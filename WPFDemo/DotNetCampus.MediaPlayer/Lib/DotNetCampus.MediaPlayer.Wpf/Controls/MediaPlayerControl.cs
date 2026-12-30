using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DotNetCampus.MediaPlayer.MediaFoundation.Wpf;
#if FEATURE_FFMPEG
using System.IO;
using DotNetCampus.MediaPlayer.WpfFFmpeg;
#endif

namespace DotNetCampus.MediaPlayer.Wpf;

public enum PlaybackEngine
{
    Automatic,
    MediaFoundation,
#if FEATURE_FFMPEG
    FFmpeg,
#endif
}

/// <summary>在 UI 线程上管理当前媒体的播放视图。</summary>
public sealed class MediaPlayerControl : Grid, IDisposable
{
    private sealed record Player
    (
        FrameworkElement View,
        Action Play,
        Action Pause,
        Action<TimeSpan> Seek,
        Func<TimeSpan> Position,
        Func<TimeSpan?> Duration,
        Action<double> Volume,
        Action<bool> Mute,
        Action<double> Rate,
        Action Unsubscribe
    );

    private Player? _player;
    private string? _source;
    private bool _disposed;
    private bool _ready;
    private bool _opened;
    private bool _playing;
    private TimeSpan _position;
    private double _volume = 1;
    private bool _muted;
    private double _rate = 1;
#if FEATURE_FFMPEG
    private bool _automatic;
    private Exception? _originalError;
#endif

    /// <summary>下次打开媒体时使用的引擎。</summary>
    public PlaybackEngine Engine { get; set; } = PlaybackEngine.Automatic;

    /// <summary>当前视图实际使用的引擎，未打开或已关闭时为 null。</summary>
    public PlaybackEngine? ActiveEngine => _player?.View switch
    {
        HwndView => PlaybackEngine.MediaFoundation,
#if FEATURE_FFMPEG
        FFmpegView => PlaybackEngine.FFmpeg,
#endif
        _ => null
    };

    /// <summary>自动切换到备用引擎后、打开媒体前，通知原始失败原因。</summary>
    public event EventHandler<Exception>? Fallback;

    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<Exception>? Failed;
    public event EventHandler<Exception>? Warning;

    public TimeSpan Position
    {
        get
        {
            if (_ready && _player is { } player)
            {
                try
                {
                    _position = player.Position();
                }
                catch (Exception error)
                {
                    Warn(nameof(Position), error);
                }
            }

            return _position;
        }
    }

    public TimeSpan? Duration
    {
        get
        {
            try
            {
                return _ready ? _player?.Duration() : null;
            }
            catch (Exception error)
            {
                Warn(nameof(Duration), error);
                return null;
            }
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            if (!double.IsFinite(value))
            {
                Warn(nameof(Volume), new ArgumentOutOfRangeException(nameof(Volume), value, nameof(Volume)));
                return;
            }

            _volume = Math.Clamp(value, 0, 1);
            Apply(nameof(Volume), p => p.Volume(_volume));
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            _muted = value;
            Apply(nameof(IsMuted), p => p.Mute(value));
        }
    }

    public double PlaybackRate
    {
        get => _rate;
        set
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                Warn
                (
                    nameof(PlaybackRate),
                    new ArgumentOutOfRangeException(nameof(PlaybackRate), value, nameof(PlaybackRate))
                );
                return;
            }

            _rate = value;
            Apply(nameof(PlaybackRate), p => p.Rate(value));
        }
    }

    /// <summary>释放上一个视图，异步打开指定媒体。</summary>
    public void Open(string source)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(source))
        {
            Warn(nameof(Open), new ArgumentException(nameof(source), nameof(source)));
            return;
        }

        Close();
        if (_disposed || _player != null)
        {
            return;
        }

        _source = source;
        Trace.WriteLine($"[MediaPlayerControl][Open] Source={source} Engine={Engine}");
        try
        {
#if FEATURE_FFMPEG
            _automatic = Engine == PlaybackEngine.Automatic;
            if (Engine == PlaybackEngine.FFmpeg)
            {
                OpenFFmpeg(LocalPath(source) ?? source);
                return;
            }
#endif
            AttachView(new HwndView());
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private void AttachView(HwndView view)
    {
        AttachView
        (
            new Player
            (
                view, view.Play, view.Pause, view.Seek, () => view.Position, () => view.Duration,
                v => view.Volume = v, v => view.IsMuted = v, v => view.PlaybackRate = v, Unsubscribe
            ), Subscribe
        );

        void Subscribe()
        {
            view.Loaded += OnLoaded;
            view.Opened += OnOpened;
            view.Ended += OnEnded;
            view.Failed += OnFailed;
            view.Warning += OnWarning;
        }

        void Unsubscribe()
        {
            view.Loaded -= OnLoaded;
            view.Opened -= OnOpened;
            view.Ended -= OnEnded;
            view.Failed -= OnFailed;
            view.Warning -= OnWarning;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender != _player?.View || sender is not HwndView view || _source is null)
        {
            return;
        }

        view.Loaded -= OnLoaded;
        try
        {
            view.Open(_source);
        }
        catch (Exception error)
        {
            OnFailed(view, error);
        }
    }

#if FEATURE_FFMPEG
    private void OpenFFmpeg(string path)
    {
        var view = new FFmpegView();
        AttachView(view);
        if (_player?.View != view)
        {
            return;
        }

        if (_originalError != null)
        {
            OnFallback(_originalError);
        }

        if (_player?.View == view)
        {
            view.Open(path);
        }
    }

    private void AttachView(FFmpegView view)
    {
        AttachView
        (
            new Player
            (
                view, view.Play, view.Pause, view.Seek, () => view.Position, () => view.Duration,
                v => view.Volume = v, v => view.IsMuted = v, v => view.PlaybackRate = v, Unsubscribe
            ), Subscribe
        );

        void Subscribe()
        {
            view.Opened += OnOpened;
            view.Ended += OnEnded;
            view.Failed += OnFailed;
            view.Warning += OnWarning;
        }

        void Unsubscribe()
        {
            view.Opened -= OnOpened;
            view.Ended -= OnEnded;
            view.Failed -= OnFailed;
            view.Warning -= OnWarning;
        }
    }

    private static string? LocalPath(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            return source;
        }

        return uri.IsFile ? uri.LocalPath : null;
    }
#endif

    /// <summary>开始或继续播放，尚未就绪时记录播放意图。</summary>
    public void Play()
    {
        _playing = true;
        if (!_ready || _player is not { } player)
        {
            return;
        }

        try
        {
            player.Play();
        }
        catch (Exception error)
        {
            OnFailed(player.View, error);
        }
    }

    /// <summary>暂停播放。</summary>
    public void Pause()
    {
        _playing = false;
        Apply(nameof(Pause), static p => p.Pause());
    }

    /// <summary>跳转到指定时间，保留播放或暂停状态。</summary>
    public void Seek(TimeSpan position)
    {
        _position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        Apply(nameof(Seek), p => p.Seek(_position));
    }

    /// <summary>暂停并回到起点。</summary>
    public void Stop()
    {
        var player = _player;
        Pause();
        if (player == _player)
        {
            Seek(TimeSpan.Zero);
        }
    }

    private void Apply(string action, Action<Player> change)
    {
        if (!_ready || _player is not { } player)
        {
            return;
        }

        try
        {
            change(player);
        }
        catch (Exception error)
        {
            Warn(action, error);
        }
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_player is not { } player || sender != player.View)
        {
            return;
        }

        _ready = true;
        Volume = _volume;
        if (player != _player)
        {
            return;
        }

        IsMuted = _muted;
        if (player != _player)
        {
            return;
        }

        PlaybackRate = _rate;
        if (player != _player)
        {
            return;
        }

        if (_position > TimeSpan.Zero)
        {
            Seek(_position);
        }

        if (player != _player)
        {
            return;
        }

        if (_playing)
        {
            Play();
        }

        // 回退不重复通知 Opened，避免调用方自动播放已暂停的媒体。
        if (player != _player || _opened)
        {
            return;
        }

        _opened = true;
        try
        {
            Opened?.Invoke(this, e);
        }
        catch (Exception error)
        {
            Warn(nameof(Opened), error);
        }
    }

    private void OnEnded(object? sender, EventArgs e)
    {
        if (sender != _player?.View)
        {
            return;
        }

        _playing = false;
        try
        {
            Ended?.Invoke(this, e);
        }
        catch (Exception error)
        {
            Warn(nameof(Ended), error);
        }
    }

    private void OnFailed(object? sender, Exception error)
    {
        if (_player is not { } player || sender != player.View)
        {
            return;
        }
#if FEATURE_FFMPEG
        if (_automatic && sender is HwndView && HwndView.CanRetry(error) && _source != null &&
            LocalPath(_source) is { } path && File.Exists(path))
        {
            var position = Position;
            if (player != _player)
            {
                return;
            }

            Trace.WriteLine
            (
                $"[MediaPlayerControl][Fallback] Source={_source} Position={position} Playing={_playing} Error={error}"
            );
            _originalError = error;
            ReleaseView();
            if (_originalError != error)
            {
                return;
            }

            try
            {
                OpenFFmpeg(path);
            }
            catch (Exception fallbackError)
            {
                Fail(fallbackError);
            }

            return;
        }
#endif
        Fail(error);
    }

    private void OnFallback(Exception error)
    {
        try
        {
            Fallback?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Warn(nameof(Fallback), handlerError);
        }
    }

    private void Fail(Exception error)
    {
#if FEATURE_FFMPEG
        if (_originalError != null)
        {
            error = new AggregateException(_originalError, error);
        }
#endif
        Trace.WriteLine($"[MediaPlayerControl][Failed] Source={_source} Error={error}");
        Close();
        if (_player != null || _disposed)
        {
            return;
        }

        try
        {
            Failed?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Warn(nameof(Failed), handlerError);
        }
    }

    private void OnWarning(object? sender, Exception error)
    {
        if (sender == _player?.View)
        {
            Warn(nameof(Warning), error);
        }
    }

    private void Warn(string action, Exception error)
    {
        Trace.WriteLine($"[MediaPlayerControl][{action}] Source={_source} Error={error}");
        try
        {
            Warning?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Trace.WriteLine($"[MediaPlayerControl][WarningHandler] Source={_source} Error={handlerError}");
        }
    }

    private void AttachView(Player player, Action subscribe)
    {
        _player = player;
        subscribe();
        Children.Add(player.View);
    }

    private void ReleaseView()
    {
        if (_player is not { } player)
        {
            return;
        }

        _player = null;
        _ready = false;
        var view = player.View;
        try
        {
            player.Unsubscribe();
        }
        catch (Exception error)
        {
            Warn(nameof(Player.Unsubscribe), error);
        }

        try
        {
            ((IDisposable)view).Dispose();
        }
        catch (Exception error)
        {
            Warn(nameof(Dispose), error);
        }

        try
        {
            Children.Remove(view);
        }
        catch (Exception error)
        {
            Warn(nameof(Children.Remove), error);
        }
    }

    /// <summary>释放当前视图，保留音量、静音和倍速设置。</summary>
    public void Close()
    {
        VerifyAccess();
        _source = null;
        _opened = _playing = false;
        _position = TimeSpan.Zero;
#if FEATURE_FFMPEG
        _originalError = null;
#endif
        ReleaseView();
    }

    /// <summary>永久释放控件的播放资源。</summary>
    public void Dispose()
    {
        VerifyAccess();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
    }
}
