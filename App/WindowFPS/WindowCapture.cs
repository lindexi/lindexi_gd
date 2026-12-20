using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace WindowFPS;

internal sealed class WindowCapture : IDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const int BufferCount = 2;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action _readFrames;
    private readonly Queue<TimeSpan> _frames = new();
    private readonly GraphicsCaptureItem _item;
    private readonly IDirect3DDevice _device;
    private readonly Direct3D11CaptureFramePool _pool;
    private readonly GraphicsCaptureSession _session;
    private SizeInt32 _size;
    private TimeSpan? _lastFrame;
    private int _readScheduled;
    private int _targetClosed;
    private bool _disposed;

    internal int? FailureCode { get; private set; }

    internal WindowCapture(GraphicsCaptureItem item, IDirect3DDevice device)
    {
        _item = item;
        _device = device;
        _readFrames = ReadFrames;
        _size = item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, Format, BufferCount, _size);
        try
        {
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = false;
            _pool.FrameArrived += OnFrameArrived;
            _item.Closed += OnItemClosed;
            _session.StartCapture();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool Stopped => _disposed || FailureCode.HasValue || Volatile.Read(ref _targetClosed) != 0;

    internal (bool Stopped, double? Fps) GetReading()
    {
        TrimFrames(Stopwatch.GetElapsedTime(0));
        return Stopped ? (true, null) : (false, _frames.Count == 0 ? null : _frames.Count);
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        // The frame pool callback runs on a worker; use only the owner apartment for WinRT calls.
        if (Interlocked.Exchange(ref _readScheduled, 1) == 0)
        {
            _dispatcher.InvokeAsync(_readFrames, DispatcherPriority.Background);
        }
    }

    private void ReadFrames()
    {
        // Clear before draining so a notification during the drain can schedule another pass.
        Interlocked.Exchange(ref _readScheduled, 0);
        if (Stopped)
        {
            return;
        }

        var operation = nameof(_pool.TryGetNextFrame);
        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                operation = nameof(_pool.TryGetNextFrame);
                SizeInt32 size;
                using (var frame = _pool.TryGetNextFrame())
                {
                    if (frame is null)
                    {
                        break;
                    }

                    operation = nameof(frame.SystemRelativeTime);
                    var timestamp = frame.SystemRelativeTime;
                    if (_lastFrame is null || timestamp > _lastFrame.Value)
                    {
                        _lastFrame = timestamp;
                        _frames.Enqueue(timestamp);
                        TrimFrames(timestamp);
                    }

                    operation = nameof(frame.ContentSize);
                    size = frame.ContentSize;
                }

                if (size.Width > 0 && size.Height > 0 && (size.Width != _size.Width || size.Height != _size.Height))
                {
                    operation = nameof(_pool.Recreate);
                    _pool.Recreate(_device, Format, BufferCount, size);
                    _size = size;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            Trace.TraceError($"[WindowCapture][ReadFrames] Operation={operation} Width={_size.Width} Height={_size.Height} HResult=0x{ex.HResult:X8} Error={ex}");
            FailureCode = ex.HResult;
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => Volatile.Write(ref _targetClosed, 1);

    private void TrimFrames(TimeSpan now)
    {
        var cutoff = now - TimeSpan.FromSeconds(1);
        while (_frames.TryPeek(out var timestamp) && timestamp <= cutoff)
        {
            _frames.Dequeue();
        }
    }

    /// <summary>Stops frame delivery before releasing the capture resources.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _item.Closed -= OnItemClosed;
        _pool.FrameArrived -= OnFrameArrived;
        try
        {
            _session?.Dispose();
        }
        finally
        {
            _pool.Dispose();
        }
    }
}
