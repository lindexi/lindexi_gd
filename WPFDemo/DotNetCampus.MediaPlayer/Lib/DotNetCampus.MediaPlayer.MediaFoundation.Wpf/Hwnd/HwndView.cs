using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

/// <summary>在 WPF 子窗口中承载 Media Foundation 播放会话。</summary>
public sealed partial class HwndView : HwndHost
{
    /// <summary>下次打开时使用的播放引擎，默认使用 MediaEngine。不会切换当前会话。</summary>
    public HwndPlaybackEngine PlaybackEngine { get; set; } = HwndPlaybackEngine.MediaEngine;

    public event EventHandler? Opened;
    public event EventHandler? Ended;
    public event EventHandler<Exception>? Failed;
    public event EventHandler<Exception>? Warning;

    /// <summary>在 Loaded 后打开媒体源，每次创建新会话。</summary>
    public void Open(string source)
    {
        VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (!IsLoaded || Handle == 0)
        {
            throw new InvalidOperationException(nameof(Loaded));
        }

        Close();
        var playback = _playback = new Playback(source, PlaybackEngine);
        try
        {
            OpenSession(playback);
        }
        catch (Exception error)
        {
            if (playback == _playback)
            {
                ReleaseSession(playback);
            }

            if (playback == _playback)
            {
                _playback = null;
            }

            var failure = playback.PrimaryError is { } first ? new AggregateException(first, error) : error;
            Trace.WriteLine($"[HwndView][Open] Source={source} PlaybackEngine={playback.PlaybackEngine} {failure}");
            if (failure != error)
            {
                throw failure;
            }

            throw;
        }
    }

    /// <summary>判断原生失败是否允许尝试其他打开方式，取消和关闭始终终止重试。</summary>
    public static bool CanRetry(Exception error)
    {
        if (error is AggregateException group)
        {
            return group.InnerExceptions.All(CanRetry);
        }

        if (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }

        return error is COMException and not MediaEngineException { IsAborted: true }
               && !IsCancellationOrShutdown(error.HResult);
    }

    /// <summary>释放当前会话，保留子窗口。</summary>
    public void Close()
    {
        VerifyAccess();
        var playback = _playback;
        _playback = null;
        playback?.Delay?.Stop();
        playback?.Session?.Dispose();
    }

    /// <summary>开始或继续播放。</summary>
    public void Play() => SetPlaying(true);

    /// <summary>暂停播放。</summary>
    public void Pause() => SetPlaying(false);

    /// <summary>跳转到指定时间。</summary>
    public void Seek(TimeSpan position)
    {
        var playback = Current;
        playback.SeekTarget = position;
        playback.Position = position;
        if (!playback.Ready || playback.Session is not { } session)
        {
            return;
        }

        try
        {
            session.Seek(position);
        }
        catch (Exception error) when (IsEndpointBusy(error))
        {
            OnFailed(session, error);
        }
        catch
        {
            playback.SeekTarget = null;
            throw;
        }
    }

    public TimeSpan Position
    {
        get
        {
            var playback = Current;
            if (playback.Ready && playback.Session is { } session)
            {
                playback.Position = session.Position;
                playback.SeekTarget = null;
            }

            return playback.Position;
        }
    }

    public TimeSpan? Duration
    {
        get
        {
            var playback = Current;
            if (playback.Ready && playback.Session is { } session)
            {
                playback.Duration = session.Duration;
            }

            return playback.Duration;
        }
    }

    public double Volume
    {
        get => Current is { Ready: true, Session: { } session } ? session.Volume : Current.Volume;
        set
        {
            var playback = Current;
            if (playback.Ready && playback.Session is { } session)
            {
                session.Volume = value;
            }

            playback.Volume = value;
        }
    }

    public bool IsMuted
    {
        get => Current is { Ready: true, Session: { } session } ? session.IsMuted : Current.Muted;
        set
        {
            var playback = Current;
            if (playback.Ready && playback.Session is { } session)
            {
                session.IsMuted = value;
            }

            playback.Muted = value;
        }
    }

    public double PlaybackRate
    {
        get => Current is { Ready: true, Session: { } session } ? session.PlaybackRate : Current.Rate;
        set
        {
            var playback = Current;
            if (playback.Ready && playback.Session is { } session)
            {
                session.PlaybackRate = value;
            }

            playback.Rate = value;
        }
    }
}
