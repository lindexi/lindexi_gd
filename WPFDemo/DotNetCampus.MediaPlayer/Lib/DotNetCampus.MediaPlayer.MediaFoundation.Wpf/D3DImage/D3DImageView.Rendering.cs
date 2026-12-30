using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

public sealed partial class D3DImageView
{
    private readonly D3DImage _image = new();
    private SharedVideoSurface? _surface;
    private (uint Width, uint Height) _videoSize;
    private bool _binding;
    private bool _presented;

    private void OnVideoSizeChanged(object? sender, EventArgs e)
    {
        if (sender == _session && _opened && !_failed)
        {
            UpdateVideoSize();
        }
    }

    private void UpdateVideoSize()
    {
        try
        {
            _videoSize = Session.VideoSize;
            UpdateRendering();
        }
        catch (Exception error)
        {
            HandleError(error);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => RefreshBinding();

    private void OnFrontBufferChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshBinding();

    private void RefreshBinding()
    {
        if (_binding || !IsLoaded || _surface is not { } surface || _session is not { } session)
        {
            return;
        }

        _binding = true;
        try
        {
            CompositionTarget.Rendering -= OnRendering;
            if (PresentationSource.FromVisual(this) is not HwndSource host || host.Handle == 0)
            {
                return;
            }

            if (host.Handle != _hwnd)
            {
                Recover(host.Handle, new InvalidOperationException($"HwndSource.Handle: {_hwnd} -> {host.Handle}"));
                return;
            }

            if (!_image.IsFrontBufferAvailable)
            {
                return;
            }

            surface.CheckDevice();
            if (surface.Surface != 0)
            {
                _image.Lock();
                try
                {
                    _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
                    _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface.Surface);
                    _image.AddDirtyRect(new Int32Rect(0, 0, _image.PixelWidth, _image.PixelHeight));
                }
                finally
                {
                    _image.Unlock();
                }
            }

            UpdateRendering();
        }
        catch (Exception error)
        {
            if (session == _session)
            {
                HandleError(error);
            }
        }
        finally
        {
            _binding = false;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        try
        {
            CompositionTarget.Rendering -= OnRendering;
        }
        catch (Exception error)
        {
            ReportWarning(error);
        }
    }

    private void UpdateRendering()
    {
        CompositionTarget.Rendering -= OnRendering;
        // 纯音频不需要刷新；后续格式变更仍可启动视频呈现。
        if (IsLoaded && _image.IsFrontBufferAvailable && _opened && !_failed && HasVideo)
        {
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private (int Width, int Height) GetTargetSize()
    {
        var (width, height) = _videoSize;
        if (ScalingMode != VideoScalingMode.PresentationSize || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return (checked((int)width), checked((int)height));
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = Math.Min(ActualWidth * dpi.DpiScaleX / width, ActualHeight * dpi.DpiScaleY / height);
        return (Math.Max(1, checked((int)Math.Round(width * scale))),
            Math.Max(1, checked((int)Math.Round(height * scale))));
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_binding || _retryDelay != null || !_opened || _failed || !IsLoaded || _session is not { } session ||
            _surface is not { } surface)
        {
            return;
        }

        try
        {
            if (!_image.IsFrontBufferAvailable || !HasVideo)
            {
                return;
            }

            _binding = true;
            var (width, height) = GetTargetSize();
            _image.Lock();
            try
            {
                if (surface.Surface == 0 || _image.PixelWidth != width || _image.PixelHeight != height)
                {
                    _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
                    surface.Resize(width, height);
                    _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface.Surface);
                }

                if (!session.TransferFrame(surface.Texture, width, height))
                {
                    return;
                }

                surface.Flush();
                _image.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally
            {
                _image.Unlock();
            }
        }
        catch (Exception error)
        {
            if (session == _session)
            {
                HandleError(error);
            }

            return;
        }
        finally
        {
            _binding = false;
        }

        if (session != _session)
        {
            return;
        }

        _recoveryCause = null;
        if (_presented)
        {
            return;
        }

        _presented = true;
        try
        {
            FirstFramePresented?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error)
        {
            ReportWarning(error);
        }
    }
}
