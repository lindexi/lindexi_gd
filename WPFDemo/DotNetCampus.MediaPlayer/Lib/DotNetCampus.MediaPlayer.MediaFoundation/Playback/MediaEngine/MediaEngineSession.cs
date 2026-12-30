using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using DotNetCampus.MediaPlayer.MediaFoundation.Interop;
using static DotNetCampus.MediaPlayer.MediaFoundation.Interop.MediaEngineNative;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>单媒体源会话。所有操作及释放均在创建 STA 上完成，窗口由调用方持有。</summary>
public sealed partial class MediaEngineSession : IMediaSession
{
    private readonly Thread _owner = Thread.CurrentThread;
    private readonly SynchronizationContext _context;
    private IMFMediaEngine _engine;
    private string? _nativeSource;
    private bool _fileStream;
    private Timer? _retryDelay;
    private List<Exception>? _audioErrors;
    private readonly nint _hwnd;
    private readonly nint _device;
    private readonly CompatibilityOpen _compatibility;
    private readonly bool _frameServer;
    private volatile bool _disposed;
    private string? _source;
    private bool _opened;
    private bool _failed;

    /// <summary>借用有效的 HWND 和能异步投递到当前 STA 的上下文。</summary>
    public MediaEngineSession(nint hwnd, SynchronizationContext context) : this(hwnd, 0, context)
    {
    }

    private MediaEngineSession(nint hwnd, nint d3d11Device, SynchronizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _frameServer = d3d11Device != 0;
        if (!_frameServer)
        {
            ArgumentOutOfRangeException.ThrowIfZero(hwnd);
        }

        if (_owner.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(nameof(ApartmentState.STA));
        }

        _context = context;
        _hwnd = hwnd;
        _device = d3d11Device;
        _compatibility = new(context, RetryOpen, Fail);
        try
        {
            Check(MFStartup(), nameof(MFStartup));
            try
            {
                _notify = new Notify(this);
                _engine = Create(hwnd, d3d11Device, _notify);
            }
            catch (Exception creationError)
            {
                _disposed = true;
                try
                {
                    Check(MFShutdown(), nameof(MFShutdown));
                }
                catch (Exception shutdownError)
                {
                    throw new AggregateException(creationError, shutdownError);
                }

                throw;
            }

            Trace.WriteLine($"[MediaEngine][Create] Hwnd={hwnd} D3D11Device={d3d11Device}");
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[MediaEngine][Create] Hwnd={hwnd} D3D11Device={d3d11Device} {error}");
            throw;
        }
    }

    /// <summary>启动异步加载；更换媒体源需释放并新建会话。</summary>
    public void Open(string source)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (_source != null)
        {
            throw new InvalidOperationException(nameof(Open));
        }

        _source = source;
        try
        {
            OpenNative(_compatibility.Resolve(source));
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[MediaEngine][Open] Source={source} {error}");
            if (TryRecoverOpen(error))
            {
                return;
            }

            _failed = true;
            throw;
        }
    }

    /// <summary>主路径失败后，由调用方在新会话中选择以本地文件字节流打开。</summary>
    public void OpenFileStream(string path)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_source != null)
        {
            throw new InvalidOperationException(nameof(OpenFileStream));
        }

        _source = path;
        try
        {
            OpenNative(_compatibility.Resolve(Path.GetFullPath(path)), fileStream: true);
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[MediaEngine][OpenFileStream] Source={path} {error}");
            if (TryRecoverOpen(error))
            {
                return;
            }

            _failed = true;
            throw;
        }
    }

    private void OpenNative(string address, bool fileStream = false)
    {
        _nativeSource = address;
        _fileStream = fileStream;
        if (fileStream)
        {
            Trace.WriteLine($"[MediaEngine][OpenFileStream] Source={_source} NativeSource={address}");
            MediaEngineVideo.OpenFileStream(_engine, address);
            return;
        }

        Trace.WriteLine($"[MediaEngine][Open] Source={_source} NativeSource={address}");
        Check(_engine.SetSource(address), nameof(IMFMediaEngine.SetSource));
        Check(_engine.Load(), nameof(IMFMediaEngine.Load));
    }

    private bool TryRecoverOpen(Exception error)
    {
        if (_disposed || _failed || _opened || _nativeSource == null)
        {
            return false;
        }

        if (_compatibility.TryPrepare(error))
        {
            _notify = null;
            return true;
        }

        if (error.HResult != unchecked((int)0xC00D4E85) || _audioErrors is { Count: >= 4 })
        {
            return false;
        }

        _notify = null;
        _audioErrors ??= [];
        var delay = 250 << _audioErrors.Count;
        _audioErrors.Add(error);
        Trace.WriteLine
        (
            $"[MediaEngine][RetryAudioEndpoint] Source={_source} NativeSource={_nativeSource} Attempt={_audioErrors.Count} DelayMs={delay} {error}"
        );
        _retryDelay = new Timer(PostRetry, null, delay, Timeout.Infinite);
        return true;
    }

    private void PostRetry(object? state)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _context.Post
            (
                _ =>
                {
                    if (_disposed || _failed || _opened || _retryDelay == null || _nativeSource == null)
                    {
                        return;
                    }

                    _retryDelay.Dispose();
                    _retryDelay = null;
                    RetryOpen(_nativeSource, _fileStream);
                }, null
            );
        }
        catch (Exception error)
        {
            _notificationError = error;
            Trace.WriteLine($"[MediaEngine][PostRetry] Source={_source} NativeSource={_nativeSource} {error}");
        }
    }

    private void RetryOpen(string address) => RetryOpen(address, fileStream: false);

    private void RetryOpen(string address, bool fileStream)
    {
        if (_disposed || _failed || _opened)
        {
            return;
        }

        try
        {
            VerifyAccess();
            _nativeSource = address;
            _fileStream = fileStream;
            var previous = _engine;
            _notify = new Notify(this);
            _engine = Create(_hwnd, _device, _notify);
            try
            {
                Check(previous.Shutdown(), nameof(IMFMediaEngine.Shutdown));
            }
            finally
            {
                Marshal.ReleaseComObject(previous);
            }

            OpenNative(address, fileStream);
        }
        catch (Exception error)
        {
            if (!TryRecoverOpen(error))
            {
                Fail(_compatibility.Combine(error));
            }
        }
    }

    /// <summary>打开绝对 URI 或相对文件路径。</summary>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Open(source.OriginalString);
    }

    /// <summary>开始或继续播放。</summary>
    public void Play() => Change(nameof(Play), 0, static (e, _) => e.Play());

    /// <summary>暂停播放。</summary>
    public void Pause() => Change(nameof(Pause), 0, static (e, _) => e.Pause());

    /// <summary>请求跳转到指定时间。</summary>
    public void Seek(TimeSpan position) => Change
        (nameof(IMFMediaEngine.SetCurrentTime), position, static (e, p) => e.SetCurrentTime(p.TotalSeconds));

    public TimeSpan Position => Read
        (nameof(IMFMediaEngine.GetCurrentTime), static e => TimeSpan.FromSeconds(e.GetCurrentTime()));

    /// <summary>未知或无限时长返回 null。</summary>
    public TimeSpan? Duration => Read<TimeSpan?>
    (
        nameof(IMFMediaEngine.GetDuration), static e =>
        {
            var seconds = e.GetDuration();
            return double.IsFinite(seconds) && seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null;
        }
    );

    public double Volume
    {
        get => Read(nameof(IMFMediaEngine.GetVolume), static e => e.GetVolume());
        set => Change(nameof(IMFMediaEngine.SetVolume), value, static (e, v) => e.SetVolume(v));
    }

    public bool IsMuted
    {
        get => Read(nameof(IMFMediaEngine.GetMuted), static e => e.GetMuted() != 0);
        set => Change(nameof(IMFMediaEngine.SetMuted), value, static (e, v) => e.SetMuted(v ? 1 : 0));
    }

    public double PlaybackRate
    {
        get => Read(nameof(IMFMediaEngine.GetPlaybackRate), static e => e.GetPlaybackRate());
        set => Change
        (
            nameof(IMFMediaEngine.SetPlaybackRate), value, static (engine, rate) =>
            {
                // Media Engine 在 Play 时会重新应用默认速率。
                Check(engine.SetPlaybackRate(rate), nameof(IMFMediaEngine.SetPlaybackRate));
                engine.SetDefaultPlaybackRate(rate);
                return 0;
            }
        );
    }

    public (uint Width, uint Height) VideoSize => Read
    (
        nameof(IMFMediaEngine.GetNativeVideoSize), static e =>
        {
            if (e.HasVideo() == 0)
            {
                return (0u, 0u);
            }

            Check(e.GetNativeVideoSize(out var width, out var height), nameof(IMFMediaEngine.GetNativeVideoSize));
            return (width, height);
        }
    );

    /// <summary>按 HWND 客户区物理像素设置目标矩形，帧服务器或零尺寸不更新。</summary>
    public void Resize(int width, int height)
    {
        VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (_frameServer || width == 0 || height == 0)
        {
            return;
        }

        Change
        (
            "UpdateVideoStream", new VideoRect(0, 0, width, height), static (e, rect) =>
            {
                MediaEngineVideo.Resize(e, rect);
                return 0;
            }
        );
    }

    private void VerifyAccess()
    {
        if (Thread.CurrentThread != _owner)
        {
            throw new InvalidOperationException(nameof(VerifyAccess));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private T Read<T>(string operation, Func<IMFMediaEngine, T> read)
    {
        VerifyAccess();
        try
        {
            return read(_engine);
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[MediaEngine][{operation}] Source={_source} {error}");
            throw;
        }
    }

    private void Change<T>(string operation, T value, Func<IMFMediaEngine, T, int> apply)
    {
        VerifyAccess();
        try
        {
            Check(apply(_engine, value), operation);
            Trace.WriteLine($"[MediaEngine][{operation}] Source={_source} Value={value}");
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[MediaEngine][{operation}] Source={_source} Value={value} {error}");
            throw;
        }
    }

    /// <summary>先停止接收事件，再关闭并释放引擎，最后平衡 MFStartup。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        VerifyAccess();
        _disposed = true;
        _notify = null;
        _retryDelay?.Dispose();
        _retryDelay = null;
        List<Exception>? errors = null;
        try
        {
            Check(_engine.Shutdown(), nameof(IMFMediaEngine.Shutdown));
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        try
        {
            Marshal.ReleaseComObject(_engine);
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        try
        {
            Check(MFShutdown(), nameof(MFShutdown));
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        try
        {
            _compatibility.Dispose();
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        if (errors != null)
        {
            var failure = new AggregateException(nameof(Dispose), errors);
            Trace.WriteLine($"[MediaEngine][Dispose] Source={_source} {failure}");
            throw failure;
        }

        Trace.WriteLine($"[MediaEngine][Dispose] Source={_source}");
    }
}
