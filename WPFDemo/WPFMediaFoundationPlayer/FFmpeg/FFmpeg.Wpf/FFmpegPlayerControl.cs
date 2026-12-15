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
    private readonly Stopwatch _audioProgress = new();
    private D3D11Presenter? _presenter;
    private VideoDecoder? _decoder;
    private AudioPlayback? _audio;
    private D3D11VideoDecoder.Frame? _pending;
    private string? _path;
    private TimeSpan _clockOrigin;
    private TimeSpan _start;
    private TimeSpan _mediaPosition;
    private TimeSpan _videoTimestampOffset;
    private bool _audioClock, _videoEnded, _ended, _presented, _playing, _disposed;
    private double _volume = 1;
    private double _playbackRate = 1;
    private bool _muted;

    /// <summary>调度器上的播放失败或 HWND 清理失败；同步操作的终止失败直接抛出，成功恢复的错误记录在 Trace 中。</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>首次成功提交视频帧给交换链或 WPF 图像；响应时可读取 <see cref="IsSoftwareRendering"/>。</summary>
    public event EventHandler? FirstFramePresented;

    /// <summary>视频和音频自然结束。</summary>
    public event EventHandler? PlaybackEnded;

    /// <summary>最新的媒体播放位置。</summary>
    public TimeSpan Position { get; private set; }

    /// <summary>媒体时长估计；未知时为零，播放时可根据实际位置补正。</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>当前文件是否有选中的可解码视频轨。</summary>
    public bool HasVideo => _decoder != null;

    /// <summary>当前文件是否有选中的可解码音轨。</summary>
    public bool HasAudio => _audio?.HasAudio == true;

    /// <summary>当前播放是否使用 FFmpeg 软件解码和 WPF 图像，而不是 D3D11VA。</summary>
    public bool IsSoftwareRendering { get; private set; }

    /// <summary>播放倍率：0.5、1、1.5 或 2（默认 1）。不支持的正倍率不会改变当前倍率。</summary>
    public double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            Dispatcher.VerifyAccess();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == _playbackRate) return;
            if (value is not (0.5 or 1 or 1.5 or 2))
            {
                Trace.TraceWarning("FFmpeg audio.rate: unsupported rate={0}; retaining rate={1}", value, _playbackRate);
                return;
            }

            if (_audioClock && _audio is { } audio && _path is { } path)
            {
                ChangeAudioRate(path, audio, value);
                return;
            }

            if (_path != null) UpdatePosition();
            _playbackRate = value;
            StartFallbackClock();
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
            if (TryAudioSetting("volume", () => { if (_audio is { } audio) audio.Volume = value; }))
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
            if (TryAudioSetting("mute", () => { if (_audio is { } audio) audio.IsMuted = value; }))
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
            RunAudio("resume", audio => audio.Play());
            if (!_audioClock && !_videoEnded) _clock.Start();
            _playing = true;
            if (_audioClock) _audioProgress.Restart();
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
        try { PauseCore(); }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            StopAfterFailure(error);
            throw;
        }
    }

    private void PauseCore()
    {
        _playing = false;
        _timer.Stop();
        _clock.Stop();
        _audioProgress.Reset();
        RunAudio("pause", audio => audio.Pause());
        UpdatePosition();
    }

    /// <summary>尝试跳转并保留播放或暂停状态；无法准备替换流时保留原流。</summary>
    public void Seek(TimeSpan position)
    {
        Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        if (_path is not { } path) return;
        if (position > TimeSpan.MaxValue - TimeSpan.FromMinutes(1))
        {
            // Leave room for timestamps and clock advancement after the seek.
            Trace.TraceWarning("FFmpeg seek: recovery=retain-current-streams reason=position-outside-clock-range");
            return;
        }
        bool resume = _playing;
        VideoDecoder? video = null;
        AudioPlayback? audio = null;
        D3D11VideoDecoder.Frame? pending = null;
        bool videoEnded = false;
        bool committed = false;
        try
        {
            try
            {
                if (_decoder is { } currentVideo)
                    video = OpenVideo(path, position, currentVideo.IsHardware, probe: true, out pending, out videoEnded)
                        ?? throw new InvalidOperationException("The active video stream could not be reopened.");
                if (HasAudio)
                {
                    audio = CreateAudio(path, position, _playbackRate);
                    if (!audio.HasAudio) throw new InvalidOperationException("The active audio stream could not be reopened.");
                    if (resume)
                    {
                        audio.Play();
                        if (audio.IsFinished && (video == null || videoEnded))
                            throw new InvalidOperationException("No playable samples at the requested position.");
                    }
                    else if (position > TimeSpan.Zero && (video == null || videoEnded) &&
                        (audio.Duration > TimeSpan.Zero ? position >= audio.Duration : videoEnded))
                    {
                        // The paused audio API cannot verify PCM without starting the endpoint.
                        throw new InvalidOperationException("No confirmed playable stream at the requested position.");
                    }
                }
                else if (videoEnded && position > TimeSpan.Zero)
                {
                    throw new InvalidOperationException("No video frame at the requested position.");
                }
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                TraceRecovery("seek", "retain-current-streams", error);
                return;
            }

            committed = true;
            var previousAudio = _audio;
            var previousVideo = _decoder;
            SetStreams(video, audio, position, pending, videoEnded);
            DisposeReplacedStreams(previousVideo, previousAudio);
            ConfigureVideoOutput();
            if (!ReferenceEquals(_decoder, video) || !ReferenceEquals(_audio, audio)) return;
            if (resume)
            {
                if (!_audioClock && !_videoEnded) _clock.Start();
                if (_audioClock) _audioProgress.Restart();
                _playing = true;
                _timer.Start();
            }
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            if (committed) StopAfterFailure(error);
            throw;
        }
        finally
        {
            if (!committed) DisposeReplacedStreams(video, audio);
        }

        if (!resume)
        {
            bool first;
            try { first = RenderFramesWithFallback(preview: true); }
            catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
            {
                StopAfterFailure(error);
                throw;
            }
            if (first) FirstFramePresented?.Invoke(this, EventArgs.Empty);
        }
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
        bool tryHardware = !IsSoftwareRendering;
        CloseStreams();
        if (_path is not { } path) throw new InvalidOperationException();
        Exception? videoFailure = null;
        Exception? audioFailure = null;
        try { _decoder = OpenVideo(path, position, tryHardware, probe: false, out _, out _); }
        catch (Exception error) when (IsRecoverable(error)) { videoFailure = error; }
        try { _audio = CreateAudio(path, position, _playbackRate); }
        catch (Exception error) when (IsRecoverable(error)) { audioFailure = error; }

        if (!HasVideo && !HasAudio)
        {
            Exception? failure = videoFailure == null || audioFailure == null
                ? videoFailure ?? audioFailure : new AggregateException(videoFailure, audioFailure);
            Trace.TraceError("FFmpeg playback.open: reason=no-decodable-streams");
            ExceptionBoundary.ThrowIfAny(failure);
            throw new NotSupportedException("No decodable audio or video stream was found.");
        }
        if (videoFailure != null) TraceRecovery("video.open", "audio-only", videoFailure);
        if (audioFailure != null) TraceRecovery("audio.open", "video-only", audioFailure);
        SetStreams(_decoder, _audio, position);
        ConfigureVideoOutput();
    }

    private VideoDecoder? OpenVideo(string path, TimeSpan position, bool tryHardware, bool probe,
        out D3D11VideoDecoder.Frame? pending, out bool ended)
    {
        D3D11VideoDecoder.Frame? candidateFrame = null;
        bool candidateEnded = false;
        VideoDecoder? video;
        try { video = OpenVideoCandidate(tryHardware); }
        catch (Exception hardwareError) when (tryHardware && IsRecoverable(hardwareError) &&
            (hardwareError is HardwareVideoException || _presenter != null))
        {
            TraceRecovery("video.open", "software-video", hardwareError);
            try { video = OpenVideoCandidate(false); }
            catch (Exception softwareError) when (IsRecoverable(softwareError))
            {
                throw new AggregateException(hardwareError, softwareError);
            }
        }

        pending = candidateFrame;
        ended = candidateEnded;
        return video;

        VideoDecoder? OpenVideoCandidate(bool hardware)
        {
            var candidate = new VideoDecoder(path, position, hardware ? GetHardwareDevice : null);
            try
            {
                if (!candidate.HasVideo)
                {
                    candidate.Dispose();
                    return null;
                }
                if (probe)
                {
                    candidateEnded = !candidate.TryReadFrame(out var frame);
                    if (!candidateEnded) candidateFrame = frame;
                }
                return candidate;
            }
            catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
            {
                Exception? failure = error;
                ExceptionBoundary.Capture(ref failure, candidate.Dispose);
                ExceptionBoundary.ThrowIfAny(failure);
                throw;
            }
        }
    }

    private void SetStreams(VideoDecoder? video, AudioPlayback? audio, TimeSpan position,
        D3D11VideoDecoder.Frame? pending = null, bool videoEnded = false)
    {
        _decoder = video;
        _audio = audio;
        _pending = pending;
        _clock.Reset();
        _audioProgress.Reset();
        _start = _clockOrigin = _mediaPosition = Position = position;
        _videoTimestampOffset = TimeSpan.Zero;
        var videoDuration = video?.Duration ?? TimeSpan.Zero;
        var audioDuration = audio?.Duration ?? TimeSpan.Zero;
        Duration = videoDuration > audioDuration ? videoDuration : audioDuration;
        _audioClock = HasAudio;
        _videoEnded = video == null || videoEnded;
        _ended = false;
    }

    private static void DisposeReplacedStreams(VideoDecoder? video, AudioPlayback? audio)
    {
        Exception? failure = null;
        if (audio != null) ExceptionBoundary.Capture(ref failure, audio.Dispose);
        if (video != null) ExceptionBoundary.Capture(ref failure, video.Dispose);
        if (failure != null) TraceRecovery("streams.dispose", "continue", failure);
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
            TryAudioSetting("initial-volume", () => audio.Volume = _volume);
            TryAudioSetting("initial-mute", () => audio.IsMuted = _muted);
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
        _audioProgress.Reset();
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

    private void ChangeAudioRate(string path, AudioPlayback audio, double rate)
    {
        AudioPlayback? replacement = null;
        try
        {
            RunAudio("rate-pause", current => current.Pause());
            UpdatePosition();
            if (!_audioClock)
            {
                _playbackRate = rate;
                StartFallbackClock();
                return;
            }
            TimeSpan position = _mediaPosition;
            try
            {
                replacement = CreateAudio(path, position, rate);
                if (!replacement.HasAudio) throw new InvalidOperationException("The active audio stream could not be reopened.");
                if (_playing) replacement.Play();
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                TraceRecovery("audio.rate", "retain-current-rate", error);
                DisposeReplacedStreams(null, replacement);
                replacement = null;
                if (_playing) RunAudio("rate-resume", current => current.Play());
                return;
            }
            _audio = replacement;
            replacement = null;
            _start = position;
            if (_playing) _audioProgress.Restart();
            _playbackRate = rate;
            DisposeReplacedStreams(null, audio);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            StopAfterFailure(error);
            throw;
        }
        finally { DisposeReplacedStreams(null, replacement); }
    }

    private static bool TryAudioSetting(string stage, Action apply)
    {
        try { apply(); return true; }
        catch (Exception error) when (IsRecoverable(error))
        {
            TraceRecovery($"audio.{stage}", "keep-playing", error);
            return false;
        }
    }

    private void RunAudio(string stage, Action<AudioPlayback> action)
    {
        if (_audio is not { HasAudio: true } audio) return;
        try { action(audio); }
        catch (Exception error) when (IsRecoverable(error) && HasVideo && !_videoEnded)
        {
            _audio = null;
            StartFallbackClock();
            TraceRecovery($"audio.{stage}", "video-only", error);
            DisposeReplacedStreams(null, audio);
        }
    }

    private void StartFallbackClock()
    {
        _audioClock = false;
        _audioProgress.Reset();
        _clockOrigin = _mediaPosition;
        _clock.Reset();
        if (_playing && !_videoEnded) _clock.Start();
    }

    private void UpdatePosition()
    {
        if (_audioClock)
        {
            RunAudio("position", audio =>
            {
                var position = _start + audio.Position;
                if (position > _mediaPosition)
                {
                    _mediaPosition = position;
                    if (_playing) _audioProgress.Restart();
                }
                if (audio.IsFinished) StartFallbackClock();
                else if (_playing && _audioProgress.Elapsed >= TimeSpan.FromSeconds(5))
                    throw new TimeoutException("The audio clock did not advance during playback.");
            });
        }
        else if (_clock.IsRunning || _playing || _clock.ElapsedTicks != 0)
        {
            _mediaPosition = _clockOrigin + _clock.Elapsed * _playbackRate;
        }
        Position = _mediaPosition;
        if (Position > Duration) Duration = Position;
    }

    private void ConfigureVideoOutput()
    {
        bool hardware = _decoder?.IsHardware == true;
        if (!hardware)
        {
            var presenter = _presenter;
            _presenter = null;
            if (presenter != null)
            {
                Exception? failure = null;
                ExceptionBoundary.Capture(ref failure, presenter.Dispose);
                if (failure != null) TraceRecovery("presenter.dispose", "continue", failure);
            }
        }
        IsSoftwareRendering = !hardware && HasVideo;
        // A child HWND always draws above WPF content, even if the Image is later in the visual tree.
        _host.Visibility = hardware ? Visibility.Visible : Visibility.Collapsed;
        if (!IsSoftwareRendering) _softwareImage.Source = null;
        _softwareImage.Visibility = IsSoftwareRendering ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool RenderFramesWithFallback(bool preview)
    {
        try { return RenderFrames(preview); }
        catch (Exception videoError) when (IsRecoverable(videoError))
        {
            Exception failure = videoError;
            if (_decoder?.IsHardware == true && _path is { } path)
            {
                // Leave audio and its clock in place while reopening only video.
                TraceRecovery("video.playback", "software-video", videoError);
                var previous = _decoder;
                _decoder = null;
                _pending = null;
                DisposeReplacedStreams(previous, null);
                try
                {
                    _decoder = OpenVideo(path, _mediaPosition, tryHardware: false, probe: true, out _pending, out _videoEnded)
                        ?? throw new InvalidOperationException("The video stream could not be reopened in software.");
                    if (_videoEnded && !_presented)
                        throw new InvalidOperationException("The software decoder did not produce a video frame at the current position.");
                    _videoTimestampOffset = TimeSpan.Zero;
                    ConfigureVideoOutput();
                    return RenderFrames(preview);
                }
                catch (Exception softwareError) when (IsRecoverable(softwareError))
                {
                    failure = new AggregateException(videoError, softwareError);
                }
            }

            if (_audio is not { HasAudio: true, IsFinished: false })
            {
                ExceptionBoundary.ThrowIfAny(failure);
                throw;
            }
            TraceRecovery("video.playback", "audio-only", failure);
            var decoder = _decoder;
            _decoder = null;
            _pending = null;
            _videoEnded = true;
            DisposeReplacedStreams(decoder, null);
            ConfigureVideoOutput();
            return false;
        }
    }

    private static bool IsRecoverable(Exception error) => error switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsRecoverable),
        OperationCanceledException or OutOfMemoryException or AccessViolationException or SEHException or StackOverflowException => false,
        _ => error.InnerException is not { } cause || IsRecoverable(cause),
    };

    private static void TraceRecovery(string stage, string recovery, Exception error)
    {
        Trace.TraceWarning("FFmpeg {0}: recovery={1} exception={2} hresult=0x{3:X8}",
            stage, recovery, error.GetType().Name, error.HResult);
        if (error is AggregateException aggregate)
        {
            foreach (var cause in aggregate.InnerExceptions) TraceRecovery(stage, recovery, cause);
        }
        else if (error.InnerException is { } cause) TraceRecovery(stage, recovery, cause);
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
            var due = pending.Position - _videoTimestampOffset;
            // Without an audio master, don't strand playback behind an implausibly distant timestamp.
            if (!_audioClock && !preview && due > _mediaPosition && due - _mediaPosition > TimeSpan.FromSeconds(10))
            {
                Trace.TraceWarning("FFmpeg video.timestamp: recovery=rebase frame={0} position={1}", pending.Position, _mediaPosition);
                _videoTimestampOffset = pending.Position - _mediaPosition;
                due = _mediaPosition;
            }
            if (!preview && due > _mediaPosition) break;
            _pending = null;
            if (!preview && _presented && due < _mediaPosition && _mediaPosition - due > TimeSpan.FromMilliseconds(100)) continue;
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
            RunAudio("pump", audio => audio.Pump());
            UpdatePosition();
            bool first = RenderFramesWithFallback(preview: false);
            bool ended = _videoEnded && (!HasAudio || _audio!.IsFinished);
            if (ended)
            {
                PauseCore();
                Duration = Position;
                _ended = true;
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
        if (error is AggregateException aggregate)
            foreach (var cause in aggregate.InnerExceptions) TraceRecovery("playback.failed", "none", cause);
        if (Failed is not { } handlers) return;

        Exception? failure = error;
        foreach (EventHandler<Exception> handler in handlers.GetInvocationList())
            ExceptionBoundary.Capture(ref failure, () => handler(this, error));
        if (failure != error && failure != null)
            Trace.TraceError("FFmpeg playback.notify-failed: exception={0} hresult=0x{1:X8}", failure.GetType().Name, failure.HResult);
    }
}
