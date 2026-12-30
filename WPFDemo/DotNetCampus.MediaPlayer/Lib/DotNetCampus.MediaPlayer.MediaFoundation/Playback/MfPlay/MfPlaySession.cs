using System.Diagnostics;
using System.Runtime.InteropServices;
using DotNetCampus.MediaPlayer.MediaFoundation.Interop;
using static DotNetCampus.MediaPlayer.MediaFoundation.Interop.MfPlayNative;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>单媒体源 MFPlay 会话，所有操作和释放均在创建 STA 上完成。</summary>
public sealed partial class MfPlaySession : IMediaSession
{
    private readonly Thread _owner = Thread.CurrentThread;
    private readonly SynchronizationContext _context;
    private IMFPMediaPlayer _player;
    private readonly nint _hwnd;
    private readonly CompatibilityOpen _compatibility;
    private volatile bool _disposed;
    private string? _source;
    private bool _opened;
    private bool _failed;

    /// <summary>借用播放窗口和能异步投递到当前 STA 的上下文。</summary>
    public MfPlaySession(nint hwnd, SynchronizationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfZero(hwnd);
        if (_owner.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException(nameof(ApartmentState.STA));
        }

        _context = context;
        _hwnd = hwnd;
        _compatibility = new(context, RetryOpen, Fail);
        Trace.WriteLine($"[MfPlay][Create] Hwnd={hwnd}");
        // MFPlay 自行平衡 MFStartup/MFShutdown，默认在创建线程回调。
        Check
        (
            MFPCreateMediaPlayer(null, 0, 0, new Callback(this, false), hwnd, out _player), nameof(MFPCreateMediaPlayer)
        );
    }

    /// <summary>异步打开本地路径或 URI，每个会话只能打开一次。</summary>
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
            if (!_opened && _compatibility.TryPrepare(error))
            {
                return;
            }

            _failed = true;
            throw;
        }
    }

    private void OpenNative(string address)
    {
        Trace.WriteLine($"[MfPlay][Open] Source={_source} NativeSource={address}");
        Check(_player.CreateMediaItemFromURL(address, 0, 0, 0), nameof(IMFPMediaPlayer.CreateMediaItemFromURL));
    }

    private void RetryOpen(string address)
    {
        VerifyAccess();
        Check
        (
            MFPCreateMediaPlayer(null, 0, 0, new Callback(this, true), _hwnd, out var player),
            nameof(MFPCreateMediaPlayer)
        );
        var previous = _player;
        _player = player;
        ReleasePlayer(previous);
        OpenNative(address);
    }

    /// <summary>开始或继续播放。</summary>
    public void Play() => Change(nameof(Play), null, static p => p.Play());

    /// <summary>暂停播放。</summary>
    public void Pause() => Change(nameof(Pause), null, static p => p.Pause());

    /// <summary>请求跳转到指定时间。</summary>
    public void Seek(TimeSpan position) => Change
    (
        nameof(IMFPMediaPlayer.SetPosition), position,
        p => p.SetPosition(Guid.Empty, new PropVariant { Type = (ushort)VarEnum.VT_I8, Ticks = position.Ticks })
    );

    /// <summary>当前播放位置。</summary>
    public TimeSpan Position => ReadTime(false) ?? TimeSpan.Zero;

    /// <summary>媒体时长，未知时返回 null。</summary>
    public TimeSpan? Duration => ReadTime(true);

    /// <summary>播放音量。</summary>
    public double Volume
    {
        get
        {
            VerifyAccess();
            Check(_player.GetVolume(out var value), nameof(IMFPMediaPlayer.GetVolume));
            return value;
        }
        set => Change(nameof(IMFPMediaPlayer.SetVolume), value, p => p.SetVolume((float)value));
    }

    /// <summary>是否静音。</summary>
    public bool IsMuted
    {
        get
        {
            VerifyAccess();
            Check(_player.GetMute(out var value), nameof(IMFPMediaPlayer.GetMute));
            return value != 0;
        }
        set => Change(nameof(IMFPMediaPlayer.SetMute), value, p => p.SetMute(value ? 1 : 0));
    }

    /// <summary>播放速率。</summary>
    public double PlaybackRate
    {
        get
        {
            VerifyAccess();
            Check(_player.GetRate(out var value), nameof(IMFPMediaPlayer.GetRate));
            return value;
        }
        set => Change(nameof(IMFPMediaPlayer.SetRate), value, p => p.SetRate((float)value));
    }

    /// <summary>窗口调整后按实际客户区刷新视频，忽略零尺寸。</summary>
    public void Resize(int width, int height)
    {
        VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (width == 0 || height == 0 || !_opened)
        {
            return;
        }

        Change(nameof(IMFPMediaPlayer.UpdateVideo), (width, height), static p => p.UpdateVideo());
    }

    /// <summary>停止通知，关闭并释放播放器，不销毁窗口。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        VerifyAccess();
        _disposed = true;
        try
        {
            ReleasePlayer(_player);
        }
        finally
        {
            _compatibility.Dispose();
        }

        Trace.WriteLine($"[MfPlay][Dispose] Source={_source}");
    }

    private void ReleasePlayer(IMFPMediaPlayer player)
    {
        try
        {
            Check(player.Shutdown(), nameof(IMFPMediaPlayer.Shutdown));
        }
        finally
        {
            Marshal.ReleaseComObject(player);
        }
    }

    private void VerifyAccess()
    {
        if (Thread.CurrentThread != _owner)
        {
            throw new InvalidOperationException(nameof(VerifyAccess));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void Check(int hr, string operation)
    {
        if (hr >= 0)
        {
            return;
        }

        Trace.WriteLine($"[MfPlay][{operation}] Source={_source} HResult=0x{hr:X8}");
        throw Error(operation, hr);
    }

    private static COMException Error(string operation, int hr) => new($"{operation}: 0x{hr:X8}", hr);

    private void Change(string operation, object? value, Func<IMFPMediaPlayer, int> apply)
    {
        VerifyAccess();
        Trace.WriteLine($"[MfPlay][{operation}] Source={_source} Value={value}");
        Check(apply(_player), operation);
    }

    private TimeSpan? ReadTime(bool duration)
    {
        VerifyAccess();
        if (!_opened)
        {
            return null;
        }

        const int AttributeNotFound = unchecked((int)0xC00D36E6);
        var operation = duration ? nameof(IMFPMediaPlayer.GetDuration) : nameof(IMFPMediaPlayer.GetPosition);
        // MFP_POSITIONTYPE_100NS 为 GUID_NULL，单位与 TimeSpan.Ticks 相同。
        var hr = duration ? _player.GetDuration(Guid.Empty, out var value) : _player.GetPosition(Guid.Empty, out value);
        try
        {
            if (duration && hr == AttributeNotFound)
            {
                return null;
            }

            Check(hr, operation);
            if (value.Type == (ushort)VarEnum.VT_EMPTY)
            {
                return null;
            }

            if (value.Type != (ushort)VarEnum.VT_I8 && value.Type != (ushort)VarEnum.VT_UI8)
            {
                throw Error(operation, unchecked((int)0x80020005));
            }

            return duration && value.Ticks < 0 ? null : TimeSpan.FromTicks(value.Ticks);
        }
        finally
        {
            Check(PropVariantClear(ref value), nameof(PropVariantClear));
        }
    }
}
