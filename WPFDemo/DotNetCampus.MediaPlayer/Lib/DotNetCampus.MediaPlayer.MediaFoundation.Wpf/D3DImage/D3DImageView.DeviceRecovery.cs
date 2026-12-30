using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

public sealed partial class D3DImageView
{
    private Exception? _recoveryCause;
    private int _audioRetries;
    private DispatcherTimer? _retryDelay;
    private bool _failed;

    private static bool IsDeviceLoss(Exception error) => unchecked((uint)error.HResult) is
        0x88760868 or 0x88760869 or 0x88760870 or 0x88760874 or // D3D9：丢失、未重置、移除、挂起
        0x887A0005 or 0x887A0006 or 0x887A0007; // DXGI：移除、挂起、重置

    private void HandleError(Exception error)
    {
        if (IsDeviceLoss(error))
        {
            Recover(_hwnd, error);
            return;
        }

        // 端点争用时，拉帧可能在音频错误送达前返回 MF_E_SHUTDOWN。
        if (unchecked((uint)error.HResult) is 0xC00D4E85 or 0xC00D3E85 &&
            _opened && _audioRetries < 4 && _session != null && !_disposed && !Dispatcher.HasShutdownStarted)
        {
            RetryAudioEndpoint(error);
            return;
        }

        Fail(error);
    }

    private void RetryAudioEndpoint(Exception error)
    {
        if (_retryDelay != null)
        {
            return;
        }

        var session = _session;
        var delay = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250 << _audioRetries++)
        };
        // 故障会话已停止，等待端点期间不能再向它请求视频帧。
        CompositionTarget.Rendering -= OnRendering;
        _retryDelay = delay;
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            if (_retryDelay != delay)
            {
                return;
            }

            _retryDelay = null;
            if (session != _session || _source == null || Dispatcher.HasShutdownStarted)
            {
                return;
            }

            var cause = _recoveryCause == null ? error : new AggregateException(_recoveryCause, error);
            _recoveryCause = null;
            Recover(_hwnd, cause);
        };
        delay.Start();
        ReportWarning(error);
    }

    private void Recover(nint hwnd, Exception cause)
    {
        if (_recoveryCause != null || _source is not { } source || _disposed || Dispatcher.HasShutdownStarted)
        {
            Fail(cause);
            return;
        }

        // 首帧提交前的连续故障属于同一次恢复，防止无效设备反复重建。
        _recoveryCause = cause;
        Trace.WriteLine($"[D3DImageView][Recover] Hwnd={hwnd} Source={source} HResult=0x{cause.HResult:X8} {cause}");
        try
        {
            CompositionTarget.Rendering -= OnRendering;
            if (_opened && _session is { } session)
            {
                try
                {
                    _position = session.Position;
                }
                catch (Exception error)
                {
                    ReportWarning(error);
                }

                if (session != _session)
                {
                    return;
                }
            }

            try
            {
                ReleaseResources();
            }
            catch (Exception error)
            {
                ReportWarning(error);
            }

            if (_recoveryCause != cause || _disposed || _failed)
            {
                return;
            }

            CreateSession(hwnd);
            Session.Open(source);
        }
        catch (Exception error)
        {
            if (_recoveryCause == cause)
            {
                Fail(error);
            }
        }
    }

    private void OnFailed(object? sender, Exception error)
    {
        if (sender == _session)
        {
            HandleError(error);
        }
    }

    private void OnWarning(object? sender, Exception error)
    {
        if (sender == _session)
        {
            ReportWarning(error);
        }
    }

    private void Fail(Exception error)
    {
        if (_failed)
        {
            return;
        }

        _failed = true;
        if (_recoveryCause is { } cause)
        {
            error = new AggregateException(cause, error);
        }

        try
        {
            ReleaseResources();
        }
        catch (Exception cleanupError)
        {
            error = new AggregateException(error, cleanupError);
        }

        Trace.WriteLine($"[D3DImageView][Failed] HResult=0x{error.HResult:X8} {error}");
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
        Trace.WriteLine($"[D3DImageView][Warning] HResult=0x{error.HResult:X8} {error}");
        try
        {
            Warning?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Trace.WriteLine($"[D3DImageView][WarningHandler] HResult=0x{handlerError.HResult:X8} {handlerError}");
        }
    }
}
