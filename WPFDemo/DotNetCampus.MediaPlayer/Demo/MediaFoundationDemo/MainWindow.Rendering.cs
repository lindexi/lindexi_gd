using System.Diagnostics;
using System.Windows;
using DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

namespace MediaPlayerDemo;

public partial class MainWindow
{
    private enum Renderer
    {
        D3DImage,
        MfPlayHwnd,
        MediaEngineHwnd
    }

    private Renderer _renderer = Renderer.D3DImage;
    private (TimeSpan Position, Playback State) _resume;
    private Exception? _imageFailure;
    private bool _presented;
    private long? _watchStart;
    private TimeSpan _watchPosition;
    private bool _closed;
    private bool UsingImage => _renderer == Renderer.D3DImage;
    private FrameworkElement CurrentView => UsingImage ? ImagePlayer : Player;

    private void OnRenderingMenu(object sender, RoutedEventArgs e) => RefreshRenderingMenu();

    private void RefreshRenderingMenu()
    {
        ImageMode.IsChecked = UsingImage;
        MfPlayMode.IsChecked = _renderer == Renderer.MfPlayHwnd;
        EngineMode.IsChecked = _renderer == Renderer.MediaEngineHwnd;
        ViewSize.IsChecked = ImagePlayer.ScalingMode == VideoScalingMode.PresentationSize;
        OriginalSize.IsChecked = ImagePlayer.ScalingMode == VideoScalingMode.NativeSize;
        ImageMode.IsEnabled = MfPlayMode.IsEnabled = EngineMode.IsEnabled =
            ViewSize.IsEnabled = OriginalSize.IsEnabled = _state != Playback.Opening;
    }

    private void OnRenderingChanged(object sender, RoutedEventArgs e)
    {
        var mode = sender == EngineMode ? Renderer.MediaEngineHwnd :
            sender == MfPlayMode ? Renderer.MfPlayHwnd : Renderer.D3DImage;
        var scale = sender == ViewSize ? VideoScalingMode.PresentationSize :
            sender == OriginalSize ? VideoScalingMode.NativeSize : ImagePlayer.ScalingMode;
        if (_state != Playback.Opening &&
            (mode != _renderer || scale != ImagePlayer.ScalingMode || _state == Playback.Failed))
        {
            _imageFailure = null;
            Notice.Text = string.Empty;
            if (Ready)
            {
                _resume = (_position, _state);
            }

            SwitchRenderer(mode, scale);
        }

        RefreshRenderingMenu();
    }

    private void SwitchRenderer(Renderer mode, VideoScalingMode scale)
    {
        Trace.WriteLine
        (
            $"[MediaFoundationDemo][SwitchRenderer] From={_renderer} To={mode} ScalingMode={scale} Position={_resume.Position} State={_resume.State} Source={_source}"
        );
        bool reopen = _source != null && _state != Playback.Empty;
        if (reopen)
        {
            SetState(Playback.Opening);
            Overlay.IsOpen = false;
            Attempt("Close", CloseView);
        }

        _renderer = mode;
        Player.PlaybackEngine =
            mode == Renderer.MfPlayHwnd ? HwndPlaybackEngine.MfPlay : HwndPlaybackEngine.MediaEngine;
        ImagePlayer.ScalingMode = scale;
        if (reopen)
        {
            OpenView(true);
        }
    }

    private void CloseView()
    {
        if (UsingImage)
        {
            ImagePlayer.Close();
        }
        else
        {
            Player.Close();
        }
    }

    private void OpenView(bool restoring)
    {
        if (_source is not { } path || _closed)
        {
            return;
        }

        _presented = false;
        _timeUnavailable = false;
        _clock.Interval = TimeSpan.FromMilliseconds(100);
        _dragging = false;
        Status.Text = restoring ? Lang.Current.Switching.ToString() : Lang.Current.Opening.ToString();
        SetState(Playback.Opening);
        ShowTime(_resume.Position, restoring ? _duration : TimeSpan.Zero);
        Surface.Focus();
        Trace.WriteLine($"[MediaFoundationDemo][Open] Renderer={_renderer} Source={path}");
        try
        {
            if (UsingImage)
            {
                ImagePlayer.Open(path);
            }
            else
            {
                Player.Open(path);
            }
        }
        catch (Exception error)
        {
            Fail("Open", error);
        }
    }

    private void OnViewFailed(object? sender, Exception error)
    {
        if (!_closed && sender == CurrentView)
        {
            Fail("Failed", error);
        }
    }

    private void OnFirstFrame(object? sender, EventArgs e)
    {
        if (!UsingImage || _closed)
        {
            return;
        }

        _presented = true;
        _watchStart = null;
        Trace.WriteLine($"[MediaFoundationDemo][FirstFrame] Source={_source}");
    }

    private void CheckFirstFrame()
    {
        if (!UsingImage || _presented)
        {
            return;
        }

        if (_state != Playback.Playing || !ImagePlayer.HasVideo || !ImagePlayer.IsVisible ||
            WindowState == WindowState.Minimized || Video.ActualWidth <= 0 || Video.ActualHeight <= 0)
        {
            _watchStart = null;
            return;
        }

        if (_watchStart == null || _position < _watchPosition)
        {
            _watchStart = Stopwatch.GetTimestamp();
            _watchPosition = _position;
            return;
        }

        // 首帧未到且播放时钟确实在走，避免将缓冲或暂停误判为呈现失败。
        if (Stopwatch.GetElapsedTime(_watchStart.Value) >= TimeSpan.FromSeconds(5) &&
            _position - _watchPosition >= TimeSpan.FromSeconds(2))
        {
            Fail("FirstFrameTimeout", new TimeoutException(Lang.Current.FirstFrameTimeout));
        }
    }

    private void StartPlayback()
    {
        try
        {
            if (UsingImage)
            {
                ImagePlayer.Play();
            }
            else
            {
                Player.Play();
            }

            SetState(Playback.Playing);
        }
        catch (Exception error)
        {
            _resume = (_position, Playback.Playing);
            Fail("Play", error, keepResume: true);
        }
    }

    private void PausePlayback()
    {
        if (UsingImage)
        {
            ImagePlayer.Pause();
        }
        else
        {
            Player.Pause();
        }
    }

    private void SetVolume(double value)
    {
        if (UsingImage)
        {
            ImagePlayer.Volume = value;
        }
        else
        {
            Player.Volume = value;
        }
    }

    private void SetMuted(bool value)
    {
        if (UsingImage)
        {
            ImagePlayer.IsMuted = value;
        }
        else
        {
            Player.IsMuted = value;
        }
    }

    private void SetRate(double value)
    {
        if (UsingImage)
        {
            ImagePlayer.PlaybackRate = value;
        }
        else
        {
            Player.PlaybackRate = value;
        }
    }
}
