using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FFmpeg.Core;

namespace FFmpeg.Wpf;

/// <summary>本地 H.264/AAC MP4 播放控件，由 WPF Dispatcher 线程拥有。</summary>
[SupportedOSPlatform("windows8.0")]
public sealed class FFmpegPlayerControl : ContentControl, IDisposable
{
    private readonly VideoHost _host;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private D3D11Presenter? _presenter;
    private D3D11VideoDecoder? _decoder;
    private AudioPlayback? _audio;
    private D3D11VideoDecoder.Frame? _pending;
    private string? _path;
    private TimeSpan _clockOrigin;
    private TimeSpan _start;
    private bool _audioClock, _videoEnded, _ended, _presented, _playing, _disposed;
    private double _volume = 1;
    private bool _muted;

    /// <summary>播放或呈现失败。</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>首次成功提交视频帧给交换链。</summary>
    public event EventHandler? FirstFramePresented;

    /// <summary>视频和音频自然结束。</summary>
    public event EventHandler? PlaybackEnded;

    /// <summary>最新的媒体播放位置。</summary>
    public TimeSpan Position { get; private set; }

    /// <summary>媒体时长，未知时为零。</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>流音量，范围为 0 到 1。</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            Dispatcher.VerifyAccess();
            if (!double.IsFinite(value) || value is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(value));
            _audio?.Volume = value;
            _volume = value;
        }
    }

    /// <summary>是否静音。</summary>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            Dispatcher.VerifyAccess();
            _audio?.IsMuted = value;
            _muted = value;
        }
    }

    /// <summary>创建视频宿主；须在控件已加载后调用 Play。</summary>
    public FFmpegPlayerControl()
    {
        _host = new VideoHost(Stop);
        Content = _host;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(5) };
        _timer.Tick += OnTick;
    }

    /// <summary>从头打开并播放本地 MP4。</summary>
    public void Play(string path)
    {
        Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_host.Handle == 0) throw new InvalidOperationException("The video host is not loaded.");
        Stop();
        try
        {
            _path = path;
            _presenter = new D3D11Presenter(_host.Handle);
            OpenAt(TimeSpan.Zero);
            Resume();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    /// <summary>开始或恢复播放。</summary>
    public void Resume()
    {
        Dispatcher.VerifyAccess();
        if (_decoder == null || _playing) return;
        if (_ended) OpenAt(TimeSpan.Zero);
        _audio?.Play();
        if (!_audioClock) _clock.Start();
        _playing = true;
        _timer.Start();
    }

    /// <summary>暂停音频和视频时钟。</summary>
    public void Pause()
    {
        Dispatcher.VerifyAccess();
        if (!_playing) return;
        _audio?.Pause();
        _clock.Stop();
        UpdatePosition();
        _playing = false;
        _timer.Stop();
    }

    /// <summary>从关键帧重新解码至目标位置，并保留播放或暂停状态。</summary>
    public void Seek(TimeSpan position)
    {
        Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        if (_decoder == null) return;
        bool resume = _playing;
        if (Duration > TimeSpan.Zero && position > Duration) position = Duration;
        try
        {
            OpenAt(position);
            if (resume) Resume();
            else RenderFrames(preview: true);
        }
        catch
        {
            Stop();
            throw;
        }
    }

    /// <summary>停止并释放当前视频和音频资源。</summary>
    public void Stop()
    {
        Dispatcher.VerifyAccess();
        try
        {
            CloseStreams();
        }
        finally
        {
            _presenter?.Dispose();
            _presenter = null;
            _path = null;
            Position = Duration = TimeSpan.Zero;
            _presented = false;
        }
    }

    /// <summary>释放音视频资源和 HWND。</summary>
    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        try { Stop(); }
        finally
        {
            _timer.Tick -= OnTick;
            _host.Dispose();
        }
    }

    private void OpenAt(TimeSpan position)
    {
        CloseStreams();
        if (_path is not { } path || _presenter is not { } presenter) throw new InvalidOperationException();
        _decoder = new D3D11VideoDecoder(path, presenter.Device, position);
        _audio = new AudioPlayback(path, position);
        _audio.Volume = _volume;
        _audio.IsMuted = _muted;
        _start = _clockOrigin = Position = position;
        Duration = _decoder.Duration;
        _audioClock = _audio.HasAudio;
        _videoEnded = _ended = false;
    }

    private void CloseStreams()
    {
        _timer.Stop();
        _clock.Reset();
        _playing = false;
        _pending = null;
        var audio = _audio;
        var decoder = _decoder;
        _audio = null;
        _decoder = null;
        try { audio?.Dispose(); }
        finally { decoder?.Dispose(); }
    }

    private void UpdatePosition()
    {
        if (_audioClock && _audio is { } audio)
        {
            Position = _start + audio.Position;
            if (audio.IsFinished)
            {
                _clockOrigin = Position;
                _audioClock = false;
                if (_playing) _clock.Start();
            }
        }
        else Position = _clockOrigin + _clock.Elapsed;
        if (Duration > TimeSpan.Zero && Position > Duration) Position = Duration;
    }

    private bool RenderFrames(bool preview)
    {
        if (_decoder is not { } decoder || _presenter is not { } presenter) return false;
        for (int i = 0; i < 8 && !_videoEnded; i++)
        {
            if (_pending == null)
            {
                if (!decoder.TryReadFrame(out var frame))
                {
                    _videoEnded = true;
                    break;
                }
                _pending = frame;
            }
            var pending = _pending.Value;
            if (!preview && pending.Position > Position) break;
            _pending = null;
            if (!preview && _presented && Position - pending.Position > TimeSpan.FromMilliseconds(100)) continue;
            if (presenter.Present(pending) && !_presented)
            {
                _presented = true;
                return true;
            }
            break;
        }
        return false;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        bool first;
        try
        {
            if (!_playing) return;
            _audio?.Pump();
            UpdatePosition();
            first = RenderFrames(preview: false);
            if (_videoEnded && (_audio?.IsFinished ?? true))
            {
                _ended = true;
                Pause();
            }
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or
            System.ComponentModel.Win32Exception or ExternalException or IOException)
        {
            try { CloseStreams(); }
            catch (ExternalException cleanupError) { error = new AggregateException(error, cleanupError); }
            Failed?.Invoke(this, error);
            return;
        }
        if (first) FirstFramePresented?.Invoke(this, EventArgs.Empty);
        if (_ended) PlaybackEnded?.Invoke(this, EventArgs.Empty);
    }
}
