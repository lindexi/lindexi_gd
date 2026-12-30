using System.Diagnostics;
using System.Runtime.InteropServices;
using DotNetCampus.MediaPlayer.MediaFoundation.Interop;
using static DotNetCampus.MediaPlayer.MediaFoundation.Interop.MfPlayNative;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

public sealed partial class MfPlaySession
{
    private volatile Exception? _notificationError;

    /// <summary>媒体已就绪，可以播放。</summary>
    public event EventHandler? Opened;

    /// <summary>播放结束。</summary>
    public event EventHandler? Ended;

    /// <summary>局部操作或通知失败。</summary>
    public event EventHandler<Exception>? Warning;

    /// <summary>媒体打开失败或播放器发生错误。</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>最近未能送达的通知异常。</summary>
    public Exception? NotificationError => _notificationError;

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Callback(MfPlaySession session, bool retry) : IMFPMediaPlayerCallback
    {
        void IMFPMediaPlayerCallback.OnMediaPlayerEvent(nint header)
        {
            try
            {
                if (!session._disposed && !session._failed && session._compatibility.IsCurrent(retry))
                {
                    session.Receive(header, retry);
                }
            }
            catch (Exception error)
            {
                session.RecordNotificationError(error);
            }
        }
    }

    private void Receive(nint pointer, bool retry)
    {
        VerifyAccess();
        var header = Marshal.PtrToStructure<EventHeader>(pointer);
        var kind = header.Kind;
        var hr = header.Result;
        var operation = kind.ToString();
        if (kind == PlayerEvent.MediaItemCreated && hr >= 0)
        {
            // 只在回调内借用媒体项，不把原生指针传给 Post。
            var item = Marshal.PtrToStructure<MediaItemCreatedEvent>(pointer).Item;
            operation = nameof(IMFPMediaPlayer.SetMediaItem);
            hr = item == 0 ? unchecked((int)0x80004003) : _player.SetMediaItem(item);
        }

        if (kind == PlayerEvent.MediaItemSet && hr >= 0 && header.PropertyStore != 0)
        {
            try
            {
                ReadStreamResults(header.PropertyStore, retry);
            }
            catch (Exception error)
            {
                PostWarning(error, retry);
            }
        }

        _context.Post
        (
            _ =>
            {
                if (_compatibility.IsCurrent(retry))
                {
                    Dispatch(kind, operation, hr);
                }
            }, null
        );
    }

    private void ReadStreamResults(nint pointer, bool retry)
    {
        var store = (IPropertyStore)Marshal.GetObjectForIUnknown(pointer);
        try
        {
            var key = new PropertyKey { Format = new Guid("A7CF9740-E8D9-4A87-BD8E-2967001FD3AD"), Id = 1 };
            var hr = store.GetValue(key, out var value);
            try
            {
                Check(hr, nameof(IPropertyStore.GetValue));
                if (value.Type == (ushort)VarEnum.VT_EMPTY)
                {
                    return;
                }

                if (value.Type is not (0x1003 or 0x1013 or 0x100A))
                {
                    throw Error("StreamRenderingResults", unchecked((int)0x80020005));
                }

                for (var i = 0; i < value.Vector.Count; i++)
                {
                    var result = Marshal.ReadInt32(value.Vector.Values, checked(i * sizeof(int)));
                    if (result < 0)
                    {
                        PostWarning(Error($"StreamRenderingResults[{i}]", result), retry);
                    }
                }
            }
            finally
            {
                Check(PropVariantClear(ref value), nameof(PropVariantClear));
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private void PostWarning(Exception error, bool retry) => _context.Post
    (
        _ =>
        {
            if (_compatibility.IsCurrent(retry))
            {
                ReportWarning(error);
            }
        }, null
    );

    private void Dispatch(PlayerEvent kind, string operation, int hr)
    {
        if (_disposed || _failed)
        {
            return;
        }

        try
        {
            VerifyAccess();
            Trace.WriteLine($"[MfPlay][{kind}] Source={_source} Operation={operation} HResult=0x{hr:X8}");
            if (kind == PlayerEvent.Error || hr < 0)
            {
                var error = Error(operation, hr);
                if (kind is PlayerEvent.Error or PlayerEvent.MediaItemCreated or PlayerEvent.MediaItemSet)
                {
                    if (_opened || !_compatibility.TryPrepare(error))
                    {
                        Fail(_opened ? error : _compatibility.Combine(error));
                    }
                }
                else
                {
                    ReportWarning(error);
                }
            }
            else if (kind == PlayerEvent.MediaItemSet && !_opened)
            {
                _opened = true;
                Opened?.Invoke(this, EventArgs.Empty);
            }
            else if (kind == PlayerEvent.PlaybackEnded)
            {
                Ended?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception error)
        {
            ReportWarning(error);
        }
    }

    private void Fail(Exception error)
    {
        if (_disposed || _failed)
        {
            return;
        }

        _failed = true;
        Trace.WriteLine($"[MfPlay][Failed] Source={_source} {error}");
        try
        {
            Failed?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            ReportWarning(handlerError);
        }
    }

    private void ReportWarning(Exception error)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            VerifyAccess();
            Trace.WriteLine($"[MfPlay][Warning] Source={_source} {error}");
            var handler = Warning;
            if (handler == null)
            {
                _notificationError = error;
            }
            else
            {
                handler(this, error);
            }
        }
        catch (Exception handlerError)
        {
            RecordNotificationError(new AggregateException(nameof(Warning), error, handlerError));
        }
    }

    private void RecordNotificationError(Exception error)
    {
        _notificationError = error;
        try
        {
            Trace.WriteLine($"[MfPlay][OnMediaPlayerEvent] Source={_source} {error}");
        }
        catch (Exception traceError)
        {
            _notificationError = new AggregateException(error, traceError);
        }
    }
}
