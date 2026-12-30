using System.Diagnostics;
using DotNetCampus.MediaPlayer.MediaFoundation.Interop;
using static DotNetCampus.MediaPlayer.MediaFoundation.Interop.MediaEngineNative;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

public sealed partial class MediaEngineSession
{
    /// <summary>借用宿主持有的线程安全 ID3D11Device，宿主应在会话释放后再释放设备。</summary>
    public static MediaEngineSession CreateFrameServer(nint d3d11Device, SynchronizationContext context)
    {
        ArgumentOutOfRangeException.ThrowIfZero(d3d11Device);
        return new MediaEngineSession(0, d3d11Device, context);
    }

    /// <summary>在创建 STA 的显示刷新时借用同一设备的 ID3D11Texture2D。没有新帧时返回 false。</summary>
    public bool TransferFrame(nint texture, int width, int height)
    {
        VerifyAccess();
        if (!_frameServer)
        {
            throw new InvalidOperationException(nameof(TransferFrame));
        }

        ArgumentOutOfRangeException.ThrowIfZero(texture);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!_opened || _failed)
        {
            return false;
        }

        try
        {
            if (_engine.HasVideo() == 0)
            {
                return false;
            }

            var hr = _engine.OnVideoStreamTick(out _);
            Check(hr, nameof(IMFMediaEngine.OnVideoStreamTick));
            if (hr != 0)
            {
                return false;
            }

            var destination = new VideoRect(0, 0, width, height);
            Check(_engine.TransferVideoFrame(texture, 0, destination, 0), nameof(IMFMediaEngine.TransferVideoFrame));
            return true;
        }
        catch (Exception error)
        {
            Trace.WriteLine
            (
                $"[MediaEngine][TransferFrame] Source={_source} Texture={texture} Width={width} Height={height} {error}"
            );
            throw;
        }
    }
}
