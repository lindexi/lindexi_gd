using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

internal sealed unsafe class WaveOutDevice : AudioDevice
{
    private const uint WaveHeaderDone = 1;
    private readonly string _path;
    private nint _device;
    private readonly nint[] _headers = new nint[BufferCount];
    private int _head;
    private int _queued;
    private long _submitted;
    private long _played;

    internal WaveOutDevice(string path)
    {
        _path = path;
        var format = Format;
        Check(waveOutOpen(out var device, uint.MaxValue, &format, 0, 0, 0), nameof(waveOutOpen));
        _device = device;
        try
        {
            for (var i = 0; i < BufferCount; i++)
            {
                var header = (WaveHeader*)NativeMemory.AllocZeroed
                    ((nuint)(sizeof(WaveHeader) + BlockFrames * BlockAlign));
                header->Data = (short*)(header + 1);
                header->Length = BlockFrames * BlockAlign;
                var result = waveOutPrepareHeader(_device, header, sizeof(WaveHeader));
                if (result != 0)
                {
                    NativeMemory.Free(header);
                    Check(result, nameof(waveOutPrepareHeader));
                }

                _headers[i] = (nint)header;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Reclaim()
    {
        while (_queued > 0 && (Volatile.Read(ref ((WaveHeader*)_headers[_head])->Flags) & WaveHeaderDone) != 0)
        {
            _head = (_head + 1) % BufferCount;
            _queued--;
        }

        if (_queued == 0)
        {
            _played = _submitted;
        }
    }

    internal override int WritableFrames
    {
        get
        {
            Reclaim();
            return (BufferCount - _queued) * BlockFrames;
        }
    }

    internal override long PlayedFrames
    {
        get
        {
            Reclaim();
            if (_queued == 0)
            {
                return _submitted;
            }

            var time = new MultimediaTime { Type = 2 };
            Check(waveOutGetPosition(_device, &time, sizeof(MultimediaTime)), nameof(waveOutGetPosition));
            // 驱动可改用字节或毫秒返回，计数器均为 32 位。
            var (scale, divisor) = time.Type switch
            {
                2 => (1L, 1L),
                4 => (1L, BlockAlign),
                1 => (Rate / 1000L, 1L),
                _ => throw new NotSupportedException($"waveOutGetPosition: Type={time.Type} Path={_path}")
            };
            var period = (1L << 32) * scale / divisor;
            var samples = _submitted / period * period + time.Value * scale / divisor;
            if (samples > _submitted + Rate / 1000)
            {
                samples -= period;
            }

            _played = Math.Clamp(samples, _played, _submitted);
            return _played;
        }
    }

    internal override void Write(ReadOnlySpan<short> samples)
    {
        var header = (WaveHeader*)_headers[(_head + _queued) % BufferCount];
        samples.CopyTo(new Span<short>(header->Data, BlockFrames * 2));
        header->Length = (uint)(samples.Length * sizeof(short));
        Check(waveOutWrite(_device, header, sizeof(WaveHeader)), nameof(waveOutWrite));
        _submitted += samples.Length / 2;
        _queued++;
    }

    internal override void Start() => Check(waveOutRestart(_device), nameof(waveOutRestart));
    internal override void Stop() => Check(waveOutPause(_device), nameof(waveOutPause));

    internal override void Reset()
    {
        Check(waveOutReset(_device), nameof(waveOutReset));
        _queued = _head = 0;
        _submitted = _played = 0;
    }

    private void Check(int result, string operation)
    {
        if (result != 0)
        {
            throw new ExternalException($"{operation}: Code={result} Path={_path}", result);
        }
    }

    /// <summary>仅释放已收回的设备缓冲。</summary>
    public override void Dispose()
    {
        if (_device == 0)
        {
            return;
        }

        TraceRelease(waveOutReset(_device), nameof(waveOutReset));
        for (var i = 0; i < _headers.Length; i++)
        {
            var header = (WaveHeader*)_headers[i];
            if (header == null)
            {
                continue;
            }

            var result = waveOutUnprepareHeader(_device, header, sizeof(WaveHeader));
            if (result == 0)
            {
                NativeMemory.Free(header);
                _headers[i] = 0;
            }
            else
            {
                TraceRelease(result, nameof(waveOutUnprepareHeader));
            }
        }

        var close = waveOutClose(_device);
        TraceRelease(close, nameof(waveOutClose));
        if (close == 0)
        {
            _device = 0;
            foreach (var address in _headers)
            {
                NativeMemory.Free((void*)address);
            }

            Array.Clear(_headers);
        }
    }

    private void TraceRelease(int result, string operation)
    {
        if (result != 0)
        {
            Trace.WriteLine($"[WaveOutDevice][Release] Operation={operation} Code={result} Path={_path}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        internal short* Data;
        internal uint Length, BytesRecorded;
        internal nuint User;
        internal uint Flags, Loops;
        internal nint Next, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    private struct MultimediaTime
    {
        internal uint Type, Value;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen
        (out nint device, uint id, WaveFormat* format, nint callback, nint instance, uint flags);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(nint device, WaveHeader* header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(nint device, WaveHeader* header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutGetPosition(nint device, MultimediaTime* time, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutPause(nint device);

    [DllImport("winmm.dll")]
    private static extern int waveOutRestart(nint device);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(nint device);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(nint device, WaveHeader* header, int size);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(nint device);
}
