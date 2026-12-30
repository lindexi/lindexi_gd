using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

/// <summary>通过共享 Direct3D 纹理在 WPF 视觉树中呈现 MediaEngine 视频帧。</summary>
public sealed partial class D3DImageView : Image, IDisposable
{
    private MediaEngineSession? _session;
    private nint _hwnd;
    private string? _source;
    private TimeSpan _position;
    private double _volume = 1;
    private double _rate = 1;
    private bool _muted;
    private bool _playing;
    private bool _opened;
    private bool _notified;
    private bool _disposed;

    private MediaEngineSession Session => _session ?? throw new InvalidOperationException(nameof(Open));

    /// <summary>创建共享纹理播放视图。</summary>
    public D3DImageView()
    {
        Source = _image;
        _image.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>视频呈现纹理的尺寸模式，默认使用视频原始尺寸。</summary>
    public VideoScalingMode ScalingMode { get; set; } = VideoScalingMode.NativeSize;

    /// <summary>当前媒体是否具有有效的视频尺寸。</summary>
    public bool HasVideo => _videoSize is (> 0, > 0);

    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<Exception>? Failed;
    public event EventHandler<Exception>? Warning;

    /// <summary>每次打开后，首帧成功提交给 WPF 时触发一次。</summary>
    public event EventHandler? FirstFramePresented;

    /// <summary>在 Loaded 后打开媒体源，每次创建新会话。</summary>
    public void Open(string source)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (!IsLoaded || PresentationSource.FromVisual(this) is not HwndSource host || host.Handle == 0)
        {
            throw new InvalidOperationException(nameof(Loaded));
        }

        Close();
        _source = source;
        try
        {
            CreateSession(host.Handle);
        }
        catch (Exception error)
        {
            HandleError(error);
            return;
        }

        try
        {
            Session.Open(source);
        }
        catch (Exception error) when (IsDeviceLoss(error))
        {
            Recover(host.Handle, error);
        }
        catch (Exception error)
        {
            try
            {
                Close();
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(error, cleanupError);
            }

            throw;
        }
    }

    private void CreateSession(nint hwnd)
    {
        _hwnd = hwnd;
        _surface = new SharedVideoSurface(hwnd);
        _session = MediaEngineSession.CreateFrameServer
            (_surface.Device, new DispatcherSynchronizationContext(Dispatcher));
        _session.Opened += OnOpened;
        _session.VideoSizeChanged += OnVideoSizeChanged;
        _session.Ended += OnEnded;
        _session.Warning += OnWarning;
        _session.Failed += OnFailed;
    }

    /// <summary>开始或继续播放。</summary>
    public void Play()
    {
        Session.Play();
        _playing = true;
    }

    /// <summary>暂停播放。</summary>
    public void Pause()
    {
        Session.Pause();
        _playing = false;
    }

    /// <summary>跳转到指定时间。</summary>
    public void Seek(TimeSpan position)
    {
        Session.Seek(position);
        _position = position;
    }

    public TimeSpan Position
    {
        get
        {
            if (_session != null && _recoveryCause != null && !_opened)
            {
                return _position;
            }

            return _position = Session.Position;
        }
    }

    public TimeSpan? Duration => Session.Duration;

    public double Volume
    {
        get => Session.Volume;
        set => _volume = Session.Volume = value;
    }

    public bool IsMuted
    {
        get => Session.IsMuted;
        set => _muted = Session.IsMuted = value;
    }

    public double PlaybackRate
    {
        get => Session.PlaybackRate;
        set => _rate = Session.PlaybackRate = value;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (sender is not MediaEngineSession session || session != _session || _failed || _opened)
        {
            return;
        }

        try
        {
            if (_recoveryCause != null)
            {
                if (_muted)
                {
                    session.IsMuted = true;
                }

                if (_volume != 1)
                {
                    session.Volume = _volume;
                }

                if (_rate != 1)
                {
                    session.PlaybackRate = _rate;
                }

                if (_position > TimeSpan.Zero)
                {
                    session.Seek(_position);
                }

                if (_playing)
                {
                    session.Play();
                }
            }

            _opened = true;
            UpdateVideoSize();
        }
        catch (Exception error)
        {
            if (session == _session)
            {
                Fail(error);
            }

            return;
        }

        if (session != _session)
        {
            return;
        }

        if (!HasVideo)
        {
            _recoveryCause = null;
        }

        if (_notified)
        {
            return;
        }

        _notified = true;
        Opened?.Invoke(this, e);
    }

    private void OnEnded(object? sender, EventArgs e)
    {
        if (sender != _session || _failed)
        {
            return;
        }

        _playing = false;
        Ended?.Invoke(this, e);
    }

    /// <summary>停止拉帧，解绑图像并释放会话和设备。</summary>
    public void Close()
    {
        VerifyAccess();
        _source = null;
        _recoveryCause = null;
        _position = default;
        _volume = _rate = 1;
        _retryDelay?.Stop();
        _retryDelay = null;
        _audioRetries = 0;
        _muted = _playing = false;
        _notified = _presented = _failed = false;
        ReleaseResources();
    }

    private void ReleaseResources()
    {
        CompositionTarget.Rendering -= OnRendering;
        var session = _session;
        var surface = _surface;
        _session = null;
        _surface = null;
        _videoSize = default;
        _opened = false;

        List<Exception>? errors = null;
        try
        {
            if (surface is { Surface: not 0 })
            {
                _image.Lock();
                try
                {
                    _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
                }
                finally
                {
                    _image.Unlock();
                }
            }
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        try
        {
            session?.Dispose();
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        try
        {
            surface?.Dispose();
        }
        catch (Exception error)
        {
            (errors ??= []).Add(error);
        }

        if (errors != null)
        {
            throw new AggregateException(nameof(Close), errors);
        }
    }

    /// <summary>永久释放视图持有的播放资源。</summary>
    public void Dispose()
    {
        VerifyAccess();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _image.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        Close();
    }
}
