using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

/// <summary>在 UI 线程控制本地媒体播放，FFmpeg 原生库由调用方配置。</summary>
public sealed class FFmpegView : Image, IDisposable
{
    private readonly object _gate = new();
    private Session? _current;
    private bool _running;
    private bool _disposed;
    private double _volume = 1;
    private bool _muted;
    private double _rate = 1;

    public event EventHandler? Opened;

    /// <summary>当前媒体首次成功显示视频帧时触发。</summary>
    public event EventHandler? FirstFramePresented;

    public event EventHandler? Ended;
    public event EventHandler<Exception>? Failed;
    public event EventHandler<Exception>? Warning;

    /// <summary>当前媒体是否有可用的视频轨道。</summary>
    public bool HasVideo
    {
        get
        {
            lock (_gate)
            {
                return _current?.HasVideo == true;
            }
        }
    }

    /// <summary>当前呈现的视频帧是否由硬件解码。</summary>
    public bool IsHardwareDecoding
    {
        get
        {
            lock (_gate)
            {
                return _current is { HasVideo: true, IsHardwareDecoding: true };
            }
        }
    }

    /// <summary>当前使用软件位图呈现视频。</summary>
    public bool IsSoftwareRendering => true;

    public TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                return _current?.Position ?? TimeSpan.Zero;
            }
        }
    }

    public TimeSpan? Duration
    {
        get
        {
            lock (_gate)
            {
                return _current?.Duration;
            }
        }
    }

    public double Volume
    {
        get => _volume;
        set
        {
            VerifyAccess();
            Trace.WriteLine($"[FFmpegView][Volume] Value={value}");
            if (!double.IsFinite(value))
            {
                Report(new ArgumentOutOfRangeException(nameof(Volume), value, nameof(Volume)), false);
                return;
            }

            lock (_gate)
            {
                _volume = Math.Clamp(value, 0, 1);
            }
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            VerifyAccess();
            Trace.WriteLine($"[FFmpegView][IsMuted] Value={value}");
            lock (_gate)
            {
                _muted = value;
            }
        }
    }

    public double PlaybackRate
    {
        get
        {
            lock (_gate)
            {
                return _rate;
            }
        }
        set
        {
            VerifyAccess();
            Trace.WriteLine($"[FFmpegView][PlaybackRate] Value={value}");
            if (!double.IsFinite(value) || value <= 0)
            {
                Report(new ArgumentOutOfRangeException(nameof(PlaybackRate), value, nameof(PlaybackRate)), false);
                return;
            }

            lock (_gate)
            {
                _rate = value;
                Monitor.Pulse(_gate);
            }
        }
    }

    /// <summary>异步打开本地文件，停在首帧。</summary>
    public void Open(string source)
    {
        VerifyAccess();
        Trace.WriteLine($"[FFmpegView][Open] Source={source}");
        var session = new Session(this, source);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_gate)
            {
                _current = session;
                if (!_running)
                {
                    _ = Task.Factory.StartNew
                        (Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    _running = true;
                }

                Monitor.Pulse(_gate);
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                if (_current == session)
                {
                    _current = null;
                }
            }

            Report(error, true);
            return;
        }

        ClearImage();
    }

    /// <summary>开始或继续播放。</summary>
    public void Play()
    {
        VerifyAccess();
        Trace.WriteLine("[FFmpegView][Play]");
        lock (_gate)
        {
            if (_current is not { } session)
            {
                return;
            }

            if (session.AtEnd)
            {
                session.RequestSeek(TimeSpan.Zero);
            }

            session.Playing = true;
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>暂停播放。</summary>
    public void Pause()
    {
        VerifyAccess();
        Trace.WriteLine("[FFmpegView][Pause]");
        lock (_gate)
        {
            if (_current is null)
            {
                return;
            }

            _current.Playing = false;
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>定位并保留播放或暂停状态。</summary>
    public void Seek(TimeSpan position)
    {
        VerifyAccess();
        Trace.WriteLine($"[FFmpegView][Seek] Position={position}");
        lock (_gate)
        {
            _current?.RequestSeek(position);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>关闭当前媒体并清空画面。</summary>
    public void Close()
    {
        VerifyAccess();
        Trace.WriteLine("[FFmpegView][Close]");
        lock (_gate)
        {
            _current = null;
            Monitor.Pulse(_gate);
        }

        ClearImage();
    }

    private void ClearImage()
    {
        try
        {
            Source = null;
        }
        catch (Exception error)
        {
            Report(error, false);
        }
    }

    /// <summary>停止播放并通知后台释放资源。</summary>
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

    private void Run()
    {
        while (true)
        {
            Session session;
            lock (_gate)
            {
                if (_current is null)
                {
                    _running = false;
                    return;
                }

                session = _current;
            }

            try
            {
                try
                {
                    session.Run();
                }
                finally
                {
                    session.Release();
                }
            }
            catch (Exception error)
            {
                session.Post
                (() =>
                    {
                        lock (_gate)
                        {
                            if (_current != session)
                            {
                                return;
                            }

                            _current = null;
                        }

                        Report(error, true);
                    }
                );
                lock (_gate)
                {
                    if (_current == session)
                    {
                        _running = false;
                        return;
                    }
                }
            }
        }
    }

    private void Report(Exception error, bool fatal)
    {
        Trace.WriteLine($"[FFmpegView][{(fatal ? "Failed" : "Warning")}] Error={error}");
        try
        {
            (fatal ? Failed : Warning)?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Trace.WriteLine($"[FFmpegView][Report] Error={handlerError}");
        }
    }

    private sealed class Session(FFmpegView view, string source)
    {
        // 控制状态由 view._gate 保护，锁内不调用解码器或用户代码。
        internal TimeSpan Position;
        internal TimeSpan? Duration;
        internal bool Playing;
        internal bool AtEnd;
        internal bool HasVideo;
        internal bool IsHardwareDecoding;
        private int _generation;
        private Exception? _renderError;

        private VideoDecoder? _video;
        private AudioOutput? _audio;
        private readonly Stopwatch _clock = new();
        private TimeSpan _position;
        private double _rate = 1;
        private Exception? _streamError;
        private bool _hasOutput;
        private bool _audioEnded;
        private bool _videoEnded;
        private bool _hasFrame;

        internal void RequestSeek(TimeSpan position)
        {
            Position = Clamp(position);
            AtEnd = false;
            _generation++;
        }

        private TimeSpan Clamp(TimeSpan position) => TimeSpan.FromTicks
            (Math.Clamp(position.Ticks, 0, Duration?.Ticks ?? long.MaxValue));

        internal void Post(Action action)
        {
            try
            {
                view.Dispatcher.InvokeAsync
                (
                    () =>
                    {
                        if (view._current != this)
                        {
                            return;
                        }

                        try
                        {
                            action();
                        }
                        catch (Exception error)
                        {
                            view.Report(error, false);
                        }
                    }, DispatcherPriority.Background
                );
            }
            catch (Exception error)
            {
                Trace.WriteLine($"[FFmpegView][Post] Error={error}");
            }
        }

        private void Warn(Exception error) => Post(() => view.Report(error, false));

        internal void Run()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(source);
            try
            {
                _video = new VideoDecoder(source);
            }
            catch (Exception error)
            {
                _streamError = error;
            }

            lock (view._gate)
            {
                if (view._current != this)
                {
                    return;
                }
            }

            try
            {
                _audio = new AudioOutput(source);
            }
            catch (Exception error)
            {
                if (_streamError != null)
                {
                    throw new AggregateException(_streamError, error);
                }

                _streamError = error;
            }

            if (_streamError != null && (_video == null || _streamError is not ExternalException external ||
                                         external.ErrorCode != ffmpeg.AVERROR_STREAM_NOT_FOUND))
            {
                Warn(_streamError);
            }

            lock (view._gate)
            {
                if (view._current != this)
                {
                    return;
                }

                HasVideo = _video != null;
                Duration = _video?.Duration ?? _audio?.Duration;
                Position = Clamp(Position);
            }

            Post(() => view.Opened?.Invoke(view, EventArgs.Empty));

            var generation = 0;
            var preview = true;
            var fromStart = true;
            while (true)
            {
                bool playing, muted;
                TimeSpan? target;
                double rate, volume;
                Exception? renderError;
                lock (view._gate)
                {
                    if (view._current != this)
                    {
                        return;
                    }

                    target = generation != _generation ? Position : null;
                    generation = _generation;
                    playing = Playing;
                    rate = view._rate;
                    volume = view._volume;
                    muted = view._muted;
                    renderError = _renderError;
                    _renderError = null;
                }

                if (renderError != null)
                {
                    DropVideo(renderError);
                }

                var seek = target.HasValue && TrySeek(target.Value);
                if (seek)
                {
                    fromStart = _position == TimeSpan.Zero;
                }

                preview |= seek;
                UpdateClock(playing, seek, rate, volume, muted);
                var again = false;
                if (_video != null && (preview || playing))
                {
                    try
                    {
                        again = UpdateVideo(_video, generation, preview);
                    }
                    catch (Exception error)
                    {
                        DropVideo(error);
                    }
                }

                preview = false;

                lock (view._gate)
                {
                    if (view._current != this)
                    {
                        return;
                    }

                    if (generation != _generation || playing != Playing || rate != view._rate || _renderError != null)
                    {
                        continue;
                    }

                    if (!AtEnd)
                    {
                        Position = Clamp(_position);
                    }

                    var eof = (_video == null || _videoEnded) && (_audio == null || _audioEnded);
                    // 从中途定位可能直接到达 EOF，不能据此判断整个文件没有输出。
                    if (eof && fromStart && !_hasOutput)
                    {
                        throw new InvalidDataException
                        (
                            $"VideoDecoder.ReadFrame/AudioOutput.Pump: EOF VideoFrames=0 AudioSamples=0 Source={source}",
                            _streamError
                        );
                    }

                    if (playing && eof)
                    {
                        Playing = false;
                        AtEnd = true;
                        Position = Duration ?? Position;
                        var completed = generation;
                        Post
                        (() =>
                            {
                                if (_generation == completed)
                                {
                                    view.Ended?.Invoke(view, EventArgs.Empty);
                                }
                            }
                        );
                        continue;
                    }

                    if (!playing || !again)
                    {
                        Monitor.Wait(view._gate, playing ? 5 : Timeout.Infinite);
                    }
                }
            }
        }

        private void UpdateClock(bool playing, bool seek, double rate, double volume, bool muted)
        {
            if (!seek && _clock.IsRunning)
            {
                _position += _clock.Elapsed * _rate;
            }

            _clock.Reset();
            var rateChanged = _rate != rate;
            _rate = rate;
            if (_audio != null)
            {
                try
                {
                    _audio.Volume = volume;
                    _audio.IsMuted = muted;
                    if (!playing || rateChanged || seek)
                    {
                        _audio.Pause();
                    }

                    if (rateChanged)
                    {
                        if (!seek && !_audioEnded)
                        {
                            _position = _audio.Position;
                        }

                        _audio.PlaybackRate = rate;
                    }

                    if (seek || rateChanged)
                    {
                        _audio.Seek(_position);
                        _audioEnded = false;
                    }

                    if (!_audioEnded)
                    {
                        if (playing)
                        {
                            _audio.Play();
                        }

                        _audioEnded = !_audio.Pump();
                        _hasOutput |= _audio.HasSubmittedSamples;
                        if (!seek)
                        {
                            _position = _audio.Position;
                        }

                        if (!_audioEnded)
                        {
                            return;
                        }
                    }
                }
                catch (Exception error) when (_video != null)
                {
                    _hasOutput |= _audio.HasSubmittedSamples;
                    _streamError = error;
                    Release(ref _audio);
                    Warn(error);
                }
            }

            if (playing)
            {
                _clock.Start();
            }
        }

        private bool TrySeek(TimeSpan target)
        {
            // 音频定位会清空设备缓冲，先确认视频可以定位。
            try
            {
                _video?.Seek(target);
            }
            catch (Exception error)
            {
                Warn(error);
                return false;
            }

            _position = target;
            _videoEnded = _hasFrame = false;
            return true;
        }

        private bool UpdateVideo(VideoDecoder video, int generation, bool preview)
        {
            if (_videoEnded)
            {
                return false;
            }

            if (!_hasFrame && !video.ReadFrame())
            {
                _videoEnded = true;
                return false;
            }

            _hasOutput = true;
            _hasFrame = true;
            if (!preview && video.Position > _position)
            {
                return false;
            }

            QueueFrame(video, generation);
            _hasFrame = false;
            return true;
        }

        private void DropVideo(Exception error)
        {
            if (_audio == null)
            {
                throw new InvalidOperationException(nameof(VideoDecoder), error);
            }

            _streamError = error;
            lock (view._gate)
            {
                HasVideo = false;
            }

            Release(ref _video);
            Warn(error);
        }

        // 单槽邮箱：UI 写位图时后台仍可覆盖下一帧，不排队积压。
        private readonly object _frameGate = new();
        private byte[] _pending = [];
        private byte[] _display = [];
        private int _width, _height, _frameGeneration;
        private bool _pendingHardwareDecoding;
        private bool _queued;
        private bool _firstFramePresented;

        private void QueueFrame(VideoDecoder video, int generation)
        {
            lock (_frameGate)
            {
                if (_pending.Length != video.Pixels.Length)
                {
                    _pending = new byte[video.Pixels.Length];
                }

                video.Pixels.CopyTo(_pending, 0);
                _width = video.Width;
                _height = video.Height;
                _frameGeneration = generation;
                _pendingHardwareDecoding = video.IsHardwareDecoding;
                if (_queued)
                {
                    return;
                }

                _queued = true;
            }

            Post(Render);
        }

        private void Render()
        {
            if (!view.HasVideo)
            {
                return;
            }

            var generation = _generation;
            int width, height;
            bool hardwareDecoding;
            lock (_frameGate)
            {
                _queued = false;
                if (_frameGeneration != generation)
                {
                    return;
                }

                (_pending, _display) = (_display, _pending);
                width = _width;
                height = _height;
                hardwareDecoding = _pendingHardwareDecoding;
            }

            var bitmap = view.Source as WriteableBitmap;
            try
            {
                if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                {
                    bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                }

                bitmap.WritePixels(new Int32Rect(0, 0, width, height), _display, checked(width * 4), 0);
                if (view.Source != bitmap)
                {
                    view.Source = bitmap;
                }
            }
            catch (Exception error)
            {
                lock (view._gate)
                {
                    _renderError = error;
                    Monitor.Pulse(view._gate);
                }

                return;
            }

            if (view.Source != bitmap)
            {
                return;
            }

            lock (view._gate)
            {
                if (view._current != this || generation != _generation || !HasVideo)
                {
                    return;
                }

                IsHardwareDecoding = hardwareDecoding;
            }

            if (!_firstFramePresented)
            {
                _firstFramePresented = true;
                view.FirstFramePresented?.Invoke(view, EventArgs.Empty);
            }
        }

        internal void Release()
        {
            Release(ref _audio);
            Release(ref _video);
        }

        private void Release<T>(ref T? decoder) where T : class, IDisposable
        {
            try
            {
                decoder?.Dispose();
            }
            catch (Exception error)
            {
                Warn(error);
            }
            finally
            {
                decoder = null;
            }
        }
    }
}
