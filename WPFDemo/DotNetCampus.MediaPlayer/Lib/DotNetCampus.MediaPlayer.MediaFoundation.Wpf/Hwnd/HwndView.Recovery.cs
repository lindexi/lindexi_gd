using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

public sealed partial class HwndView
{
    private static bool IsCancellationOrShutdown(int hr) => unchecked((uint)hr) is
        0x80004004 or 0x800704C7 or 0x800703E3 or // E_ABORT, ERROR_CANCELLED, ERROR_OPERATION_ABORTED
        0xC00D36ED or 0xC00D3E85; // MF_E_OPERATION_CANCELLED, MF_E_SHUTDOWN

    private static bool IsEndpointBusy(Exception error)
    {
        // 兼容源失败时，最后一个异常才是当前原生操作的结果。
        while (error is AggregateException { InnerExceptions.Count: > 0 } group)
        {
            error = group.InnerExceptions[^1];
        }

        return error.HResult == unchecked((int)0xC00D4E85) && error is not MediaEngineException { IsAborted: true };
    }

    private bool TryRecover(Playback playback, Exception error)
    {
        if (playback != _playback || !IsLoaded || Handle == 0 || Dispatcher.HasShutdownStarted)
        {
            return false;
        }

        if (playback.Delay != null)
        {
            return true;
        }

        if (IsEndpointBusy(error))
        {
            // MediaEngine 在 CANPLAY 之前自行重试，不再套一层退避或切换字节流。
            if ((playback.PlaybackEngine != HwndPlaybackEngine.MfPlay && !playback.Ready) ||
                playback.Errors is { Count: >= 4 })
            {
                return false;
            }

            RetryAudioEndpoint(playback, error);
            return true;
        }

        if (playback.Session is not MediaEngineSession || playback.Ready || playback.StreamPath != null ||
            error is not COMException || !CanRetry(error))
        {
            return false;
        }

        var source = playback.Source;
        if (!Path.IsPathRooted(source) && Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile)
            {
                return false;
            }

            source = uri.LocalPath;
        }

        playback.StreamPath = Path.GetFullPath(source);
        playback.PrimaryError = error;
        Trace.WriteLine($"[HwndView][OpenFileStream] Path={playback.StreamPath} HResult=0x{error.HResult:X8} {error}");
        ReleaseSession(playback);
        if (playback == _playback && IsLoaded && !Dispatcher.HasShutdownStarted)
        {
            OpenSession(playback);
        }

        return true;
    }

    private void RetryAudioEndpoint(Playback playback, Exception error)
    {
        var errors = playback.Errors ??= [];
        var delay = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250 << errors.Count)
        };
        errors.Add(error);
        playback.Delay = delay;
        if (playback.SeekTarget is { } target)
        {
            playback.Position = target;
        }
        else if (playback.Ready && playback.Session is { } session)
        {
            try
            {
                playback.Position = session.Position;
            }
            catch (Exception readError)
            {
                ReportWarning(nameof(Position), readError);
            }
        }

        if (playback != _playback)
        {
            return;
        }

        ReleaseSession(playback);
        if (playback != _playback)
        {
            return;
        }

        delay.Tick += (_, _) =>
        {
            try
            {
                delay.Stop();
                if (playback != _playback || playback.Delay != delay || Dispatcher.HasShutdownStarted)
                {
                    return;
                }

                playback.Delay = null;
                if (!IsLoaded || Handle == 0)
                {
                    throw new InvalidOperationException(nameof(Loaded));
                }

                OpenSession(playback);
            }
            catch (Exception retryError)
            {
                Fail(playback, retryError);
            }
        };
        delay.Start();
        Trace.WriteLine
        (
            $"[HwndView][RetryAudioEndpoint] Source={playback.Source} PlaybackEngine={playback.PlaybackEngine} Attempt={errors.Count} DelayMs={delay.Interval.TotalMilliseconds}"
        );
        ReportWarning(nameof(RetryAudioEndpoint), error);
    }

    private void OnFailed(object? sender, Exception error)
    {
        if (_playback is not { } playback || sender != playback.Session)
        {
            return;
        }

        try
        {
            if (TryRecover(playback, error))
            {
                return;
            }
        }
        catch (Exception recoveryError)
        {
            error = playback.PrimaryError == error || playback.Errors?.Contains(error) == true
                ? recoveryError
                : new AggregateException(error, recoveryError);
        }

        Fail(playback, error);
    }

    private void Fail(Playback playback, Exception error)
    {
        if (playback != _playback)
        {
            return;
        }

        playback.Delay?.Stop();
        ReleaseSession(playback);
        if (playback != _playback)
        {
            return;
        }

        _playback = null;
        if (playback.PrimaryError is { } first)
        {
            error = new AggregateException(first, error);
        }

        if (playback.Errors is { } errors)
        {
            error = new AggregateException([.. errors, error]);
        }

        Trace.WriteLine
            ($"[HwndView][Failed] Source={playback.Source} PlaybackEngine={playback.PlaybackEngine} {error}");
        try
        {
            Failed?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            ReportWarning(nameof(Failed), handlerError);
        }
    }

    private void OnWarning(object? sender, Exception error)
    {
        if (sender != _playback?.Session)
        {
            return;
        }

        if (sender is MfPlaySession && IsEndpointBusy(error))
        {
            OnFailed(sender, error);
        }
        else
        {
            ReportWarning(nameof(Warning), error);
        }
    }

    private void ReportWarning(string action, Exception error)
    {
        Trace.WriteLine($"[HwndView][{action}] HResult=0x{error.HResult:X8} {error}");
        try
        {
            Warning?.Invoke(this, error);
        }
        catch (Exception handlerError)
        {
            Trace.WriteLine($"[HwndView][WarningHandler] HResult=0x{handlerError.HResult:X8} {handlerError}");
        }
    }
}
