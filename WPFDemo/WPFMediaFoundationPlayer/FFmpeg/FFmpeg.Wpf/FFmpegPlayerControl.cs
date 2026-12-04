using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FFmpeg.Core;

namespace FFmpeg.Wpf;

/// <summary>本地 FFmpeg 媒体播放控件，由 WPF Dispatcher 线程拥有。</summary>
[SupportedOSPlatform("windows8.0")]
public sealed class FFmpegPlayerControl : ContentControl, IDisposable
{
    private readonly VideoHost _host;
    private readonly Image _softwareImage = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private D3D11Presenter? _presenter;
    private VideoDecoder? _decoder;
    private AudioPlayback? _audio;
    private D3D11VideoDecoder.Frame? _pending;
    private string? _path;
    private TimeSpan _clockOrigin;
    private TimeSpan _start;
    private TimeSpan _mediaPosition;
    private bool _audioClock, _videoEnded, _ended, _presented, _playing, _disposed;
    private double _volume = 1;
    private double _playbackRate = 1;
    private bool _muted;

    /// <summary>播放或呈现失败。</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>首次成功提交视频帧给交换链或 WPF 图像；响应时可读取 <see cref="IsSoftwareRendering"/>。</summary>
    public event EventHandler? FirstFramePresented;

    /// <summary>视频和音频自然结束。</summary>
    public event EventHandler? PlaybackEnded;

    /// <summary>最新的媒体播放位置。</summary>
    public TimeSpan Position { get; private set; }

    /// <summary>媒体时长，未知时为零。</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>当前文件是否有选中的可解码视频轨。</summary>
    public bool HasVideo => _decoder != null;

    /// <summary>当前文件是否有选中的可解码音轨。</summary>
    public bool HasAudio => _audio?.HasAudio == true;

    /// <summary>当前播放是否使用 FFmpeg 软件解码和 WPF 图像，而不是 D3D11VA。</summary>
    public bool IsSoftwareRendering { get; private set; }

    /// <summary>播放倍率：0.5、1、1.5 或 2（默认 1）。变速会改变音高，但不会改变媒体位置的单位。</summary>
    public double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            Dispatcher.VerifyAccess();
            ObjectDisposedException.ThrowIf(_disposed, this);
            AudioPlayback.GetOutputRate(value);
            if (value == _playbackRate) return;

            if (_audioClock && _audio is { } audio && _path is { } path)
            {
                // Stop consumption before taking the position; submitted but unplayed PCM must not be skipped.
                audio.Pause();
                TimeSpan position = _start + audio.Position;
                AudioPlayback? replacement = null;
                try
                {
                    replacement = CreateAudio(path, position, value);
                    if (_playing) replacement.Play();
                }
                catch
                {
                    try { replacement?.Dispose(); }
                    finally { if (_playing) audio.Play(); }
                    throw;
                }
                _audio = replacement;
                _start = position;
                _playbackRate = value;
                audio.Dispose();
                UpdatePosition();
            }
            else
            {
                if (_path != null) UpdatePosition();
                _clockOrigin = _mediaPosition;
                _clock.Reset();
                _playbackRate = value;
                if (_playing) _clock.Start();
            }
        }
    }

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
        _host = new VideoHost(() => StopCore(resetHostVisibility: false), NotifyFailed);
        Content = new Grid { Background = Brushes.Black, Children = { _host, _softwareImage } };
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(5) };
        _timer.Tick += OnTick;
    }

    /// <summary>从头打开并播放本地媒体文件。</summary>
    public void Play(string path)
    {
        Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Stop();
        try
        {
            _path = path;
            OpenAt(TimeSpan.Zero);
            Resume();
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            StopAfterFailure(error);
            throw;
        }
    }

    /// <summary>开始或恢复播放。</summary>
    public void Resume()
    {
        Dispatcher.VerifyAccess();
        if (_path == null || _playing) return;
        try
        {
            if (_ended) OpenAt(TimeSpan.Zero);
            _audio?.Play();
            if (!_audioClock) _clock.Start();
            _playing = true;
            _timer.Start();
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            StopAfterFailure(error);
            throw;
        }
    }

    /// <summary>暂停音频和视频时钟。</summary>
    public void Pause()
    {
        Dispatcher.VerifyAccess();
        if (!_playing) return;
        _audio?.Pause();
        _clock.Stop();
        _playing = false;
        UpdatePosition();
        _timer.Stop();
    }

    /// <summary>从关键帧重新解码至目标位置，并保留播放或暂停状态。</summary>
    public void Seek(TimeSpan position)
    {
        Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        if (_path == null) return;
        bool resume = _playing;
        if (Duration > TimeSpan.Zero && position > Duration) position = Duration;
        bool first = false;
        try
        {
            OpenAt(position);
            if (resume) Resume();
            else first = RenderFramesWithFallback(preview: true);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            StopAfterFailure(error);
            throw;
        }
        if (first) FirstFramePresented?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>停止并释放当前视频和音频资源。</summary>
    public void Stop()
    {
        Dispatcher.VerifyAccess();
        StopCore(resetHostVisibility: true);
    }

    private void StopCore(bool resetHostVisibility)
    {
        var presenter = _presenter;
        _presenter = null;
        _path = null;
        _mediaPosition = Position = Duration = TimeSpan.Zero;
        IsSoftwareRendering = _presented = _ended = false;

        Exception? failure = null;
        ExceptionBoundary.Capture(ref failure, CloseStreams);
        if (presenter != null) ExceptionBoundary.Capture(ref failure, presenter.Dispose);
        ExceptionBoundary.Capture(ref failure, () => _softwareImage.Source = null);
        ExceptionBoundary.Capture(ref failure, () => _softwareImage.Visibility = Visibility.Collapsed);
        if (resetHostVisibility)
            ExceptionBoundary.Capture(ref failure, () => _host.Visibility = Visibility.Visible);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    private void StopAfterFailure(Exception error)
    {
        Exception? failure = error;
        ExceptionBoundary.Capture(ref failure, Stop);
        if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
    }

    /// <summary>释放音视频资源和 HWND。</summary>
    public void Dispose()
    {
        Dispatcher.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        _timer.Tick -= OnTick;
        Exception? failure = null;
        ExceptionBoundary.Capture(ref failure, Stop);
        ExceptionBoundary.Capture(ref failure, ((IDisposable)_host).Dispose);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    private void OpenAt(TimeSpan position)
    {
        CloseStreams();
        if (_path is not { } path) throw new InvalidOperationException();
        try { _decoder = new VideoDecoder(path, position, IsSoftwareRendering ? null : GetHardwareDevice); }
        catch (HardwareVideoException error)
        {
            UseSoftwareRendering("open", error);
            _decoder = new VideoDecoder(path, position);
        }
        if (!_decoder.HasVideo)
        {
            _decoder.Dispose();
            _decoder = null;
            _softwareImage.Source = null;
            _softwareImage.Visibility = Visibility.Collapsed;
            _host.Visibility = Visibility.Collapsed;
            IsSoftwareRendering = false;
        }
        else if (!_decoder.IsHardware)
        {
            ShowSoftwareRendering();
        }
        _audio = CreateAudio(path, position, _playbackRate);
        if (!HasVideo && !HasAudio)
        {
            Trace.TraceError("FFmpeg playback.open: reason=no-decodable-streams");
            throw new NotSupportedException("No decodable audio or video stream was found.");
        }
        _start = _clockOrigin = _mediaPosition = Position = position;
        Duration = _decoder?.Duration is { } videoDuration && videoDuration > _audio.Duration ? videoDuration : _audio.Duration;
        _audioClock = HasAudio;
        _videoEnded = !HasVideo;
        _ended = false;
    }

    private nint GetHardwareDevice()
    {
        if (_host.Handle == 0) return 0;
        try
        {
            _presenter ??= new D3D11Presenter(_host.Handle);
            return _presenter.Device;
        }
        catch (Exception error) when (error is ExternalException or Win32Exception or NotSupportedException)
        {
            throw new HardwareVideoException("Could not initialize D3D11 presentation.", error);
        }
    }

    private AudioPlayback CreateAudio(string path, TimeSpan position, double rate)
    {
        var audio = new AudioPlayback(path, position, rate);
        try
        {
            audio.Volume = _volume;
            audio.IsMuted = _muted;
            return audio;
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, audio.Dispose);
            if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
            throw;
        }
    }

    private void CloseStreams()
    {
        _clock.Reset();
        _playing = _audioClock = false;
        _pending = null;
        var audio = _audio;
        var decoder = _decoder;
        _audio = null;
        _decoder = null;

        Exception? failure = null;
        ExceptionBoundary.Capture(ref failure, _timer.Stop);
        if (audio != null) ExceptionBoundary.Capture(ref failure, audio.Dispose);
        if (decoder != null) ExceptionBoundary.Capture(ref failure, decoder.Dispose);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    private void UpdatePosition()
    {
        if (_audioClock && _audio is { } audio)
        {
            _mediaPosition = _start + audio.Position;
            if (audio.IsFinished)
            {
                _clockOrigin = _mediaPosition;
                _audioClock = false;
                if (_playing) _clock.Start();
            }
        }
        else _mediaPosition = _clockOrigin + _clock.Elapsed * _playbackRate;
        Position = Duration > TimeSpan.Zero && _mediaPosition > Duration ? Duration : _mediaPosition;
    }

    private void UseSoftwareRendering(string stage, HardwareVideoException reason)
    {
        var cause = reason.InnerException ?? reason;
        Trace.TraceWarning("FFmpeg video.fallback: stage={0} from=d3d11va to=swscale-wpf exception={1} hresult=0x{2:X8}",
            stage, cause.GetType().Name, cause.HResult);
        _pending = null;
        var decoder = _decoder;
        _decoder = null;
        decoder?.Dispose();
        ShowSoftwareRendering();
    }

    private void ShowSoftwareRendering()
    {
        var presenter = _presenter;
        _presenter = null;
        presenter?.Dispose();
        // A child HWND always draws above WPF content, even if the Image is later in the visual tree.
        _host.Visibility = Visibility.Collapsed;
        _softwareImage.Visibility = Visibility.Visible;
        IsSoftwareRendering = true;
    }

    private bool RenderFramesWithFallback(bool preview)
    {
        try { return RenderFrames(preview); }
        catch (HardwareVideoException error) when (_presenter != null && _path is { } path)
        {
            // Reopen video only; leave WASAPI, its position, and the paused/playing state unchanged.
            TimeSpan position = _presented ? Position : _start;
            UseSoftwareRendering(preview ? "preview" : "playback", error);
            _decoder = new VideoDecoder(path, position);
            return RenderFrames(preview);
        }
    }

    private bool RenderFrames(bool preview)
    {
        if (_decoder is not { } decoder) return false;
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
            if (!preview && pending.Position > _mediaPosition) break;
            _pending = null;
            if (!preview && _presented && _mediaPosition - pending.Position > TimeSpan.FromMilliseconds(100)) continue;
            if (Present(decoder, pending) && !_presented)
            {
                _presented = true;
                Trace.TraceInformation(IsSoftwareRendering
                    ? "FFmpeg first frame: software video (swscale + WPF)."
                    : "FFmpeg first frame: D3D11VA GPU swap chain.");
                return true;
            }
            break;
        }
        return false;
    }

    private bool Present(VideoDecoder decoder, D3D11VideoDecoder.Frame frame)
    {
        if (_presenter is { } presenter)
        {
            try { return presenter.Present(frame); }
            catch (Exception error) when (error is ExternalException or Win32Exception or NotSupportedException)
            {
                throw new HardwareVideoException($"D3D11 presentation failed: {error.Message}", error);
            }
        }

        var (pixels, stride, pixelAspectRatio) = decoder.ConvertSoftwareFrame();
        // WPF sizes the image in DIPs before applying Uniform stretch; encode pixel aspect in that size.
        double dpiX = 96 / pixelAspectRatio;
        var bitmap = _softwareImage.Source as WriteableBitmap;
        if (bitmap == null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height ||
            Math.Abs(bitmap.DpiX - dpiX) > 0.001)
            bitmap = new WriteableBitmap(frame.Width, frame.Height, dpiX, 96, PixelFormats.Bgr32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, checked(stride * frame.Height), stride);
        if (!ReferenceEquals(_softwareImage.Source, bitmap)) _softwareImage.Source = bitmap;
        return true;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            if (!_playing) return;
            _audio?.Pump();
            UpdatePosition();
            bool first = RenderFramesWithFallback(preview: false);
            bool ended = _videoEnded && (_audio?.IsFinished ?? true) && (!HasVideo || Position >= Duration);
            if (ended)
            {
                _ended = true;
                Pause();
            }
            if (first) FirstFramePresented?.Invoke(this, EventArgs.Empty);
            if (ended && _ended) PlaybackEnded?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, Stop);
            NotifyFailed(failure ?? error);
        }
    }

    private void NotifyFailed(Exception error)
    {
        Trace.TraceError("FFmpeg playback.failed: exception={0} hresult=0x{1:X8}", error.GetType().Name, error.HResult);
        if (Failed is not { } handlers) return;

        Exception? failure = error;
        foreach (EventHandler<Exception> handler in handlers.GetInvocationList())
            ExceptionBoundary.Capture(ref failure, () => handler(this, error));
        if (failure != error && failure != null)
            Trace.TraceError("FFmpeg playback.notify-failed: exception={0} hresult=0x{1:X8}", failure.GetType().Name, failure.HResult);
    }
}
