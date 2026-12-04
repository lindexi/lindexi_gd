using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace WindowFPS;

internal sealed class ProcessFrameMonitor : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const ulong PresentKeyword = 0x2;
    private const int DxgiPresentStart = 42;
    private const int DxgiPresentStop = 43;
    private const int DxgiOverlayStart = 55;
    private const int DxgiOverlayStop = 56;
    private const int D3d9PresentStart = 1;
    private const int D3d9PresentStop = 2;
    private readonly int _processId;
    private readonly TraceEventSession _session;
    private readonly Task _consumer;
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Provider, int Thread, int StartId), (ulong Chain, bool Ignore)> _pending = new();
    private readonly Queue<(ulong Chain, long Timestamp)> _frames = new();
    private readonly Dictionary<ulong, (int Count, long First, long Last)> _chains = new();
    private bool _disposed;

    internal ProcessFrameMonitor(int processId)
    {
        _processId = processId;
        _session = new TraceEventSession($"WindowFPS-{Environment.ProcessId}-{Guid.NewGuid():N}")
        {
            EnableProviderTimeoutMSec = 0
        };
        try
        {
            Enable(Dxgi, [DxgiPresentStart, DxgiPresentStop, DxgiOverlayStart, DxgiOverlayStop]);
            Enable(D3d9, [D3d9PresentStart, D3d9PresentStop]);
            var source = _session.Source;
            source.AllEvents += OnEvent;
            _consumer = Task.Factory.StartNew(() => Consume(source), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            _session.Dispose();
            throw;
        }
    }

    internal bool Stopped => _consumer.IsCompleted;

    internal (int? Fps, double? Interval) GetReading()
    {
        // Real-time ETW delivers buffered events. Read a delayed one-second window on the same QPC clock.
        var end = Stopwatch.GetTimestamp() - Stopwatch.Frequency * 3 / 2;
        var start = end - Stopwatch.Frequency;
        lock (_gate)
        {
            while (_frames.TryPeek(out var frame) && frame.Timestamp <= start)
            {
                _frames.Dequeue();
            }

            _chains.Clear();
            foreach (var (chain, timestamp) in _frames)
            {
                if (timestamp <= start || timestamp > end)
                {
                    continue;
                }

                _chains[chain] = _chains.TryGetValue(chain, out var previous)
                    ? (previous.Count + 1, Math.Min(previous.First, timestamp), Math.Max(previous.Last, timestamp))
                    : (1, timestamp, timestamp);
            }

            var best = (Count: 0, First: 0L, Last: 0L);
            foreach (var chain in _chains.Values)
            {
                if (chain.Count > best.Count || (chain.Count == best.Count && chain.Last > best.Last))
                {
                    best = chain;
                }
            }

            return (best.Count == 0 ? null : best.Count, best.Count < 2 ? null :
                Stopwatch.GetElapsedTime(best.First, best.Last).TotalMilliseconds / (best.Count - 1));
        }
    }

    private void Enable(Guid provider, int[] eventIds)
    {
        _session.EnableProvider(provider, TraceEventLevel.Verbose, PresentKeyword, new TraceEventProviderOptions
        {
            ProcessIDFilter = [_processId],
            EventIDsToEnable = eventIds
        });
    }

    private void Consume(ETWTraceEventSource source)
    {
        try
        {
            source.Process();
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or InvalidOperationException or UnauthorizedAccessException)
        {
            Trace.TraceError($"[ProcessFrameMonitor][Consume] ProcessId={_processId} SessionName={_session.SessionName} Error={ex}");
        }
    }

    private void OnEvent(TraceEvent data)
    {
        if (data.ProcessID != _processId)
        {
            return;
        }

        var provider = data.ProviderGuid;
        var id = (int)data.ID;
        var startId = provider == Dxgi ? id switch
        {
            DxgiPresentStart or DxgiPresentStop => DxgiPresentStart,
            DxgiOverlayStart or DxgiOverlayStop => DxgiOverlayStart,
            _ => 0
        } : provider == D3d9 && id is D3d9PresentStart or D3d9PresentStop ? D3d9PresentStart : 0;
        if (startId == 0)
        {
            return;
        }

        var key = (provider, data.ThreadID, startId);
#pragma warning disable CS0618 // ETW uses the same QPC clock as Stopwatch; wall-clock adjustments must not affect the window.
        var timestamp = data.TimeStampQPC;
#pragma warning restore CS0618
        if (id == startId)
        {
            var pointerSize = data.PointerSize;
            if (data.EventDataLength < pointerSize + sizeof(int))
            {
                _pending.Remove(key);
                return;
            }

            var chain = pointerSize == 8 ? (ulong)Marshal.ReadInt64(data.DataStart) : (uint)Marshal.ReadInt32(data.DataStart);
            var flags = Marshal.ReadInt32(data.DataStart, pointerSize);
            var ignore = provider == Dxgi ? (flags & 1) != 0 : (flags & 4) != 0;
            _pending[key] = (chain, ignore);
            return;
        }

        if (_pending.Remove(key, out var present) && !present.Ignore &&
            data.EventDataLength >= sizeof(int) && Marshal.ReadInt32(data.DataStart) == 0)
        {
            lock (_gate)
            {
                // Store the completion timestamp, which follows the ETW delivery ordering.
                _frames.Enqueue((present.Chain, timestamp));
            }
        }
    }

    /// <summary>Stops the real-time ETW session and releases its consumer.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _session.Dispose();
        }
    }
}
