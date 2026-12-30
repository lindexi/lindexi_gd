using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

internal sealed unsafe class WasapiDevice : AudioDevice
{
    private const uint AutoConvertPcm = 0x80000000;
    private const uint SrcDefaultQuality = 0x08000000;
    private readonly string _path;
    private readonly int _capacity;
    private IAudioClient? _client;
    private IAudioRenderClient? _render;
    private bool _initializedCom;
    private bool _started;
    private long _submitted;

    internal WasapiDevice(string path)
    {
        _path = path;
        try
        {
            var result = CoInitializeEx(0, 0);
            // RPC_E_CHANGED_MODE 表示线程已有其他公寓，不配对调用 CoUninitialize。
            if (result != unchecked((int)0x80010106))
            {
                Check(result, nameof(CoInitializeEx));
                _initializedCom = true;
            }

            _client = OpenClient();
            var format = Format;
            const long duration = TimeSpan.TicksPerSecond * BlockFrames * BufferCount / Rate;
            Check
            (
                _client.Initialize(0, AutoConvertPcm | SrcDefaultQuality, duration, 0, &format, null),
                "IAudioClient.Initialize"
            );
            Check(_client.GetBufferSize(out _capacity), "IAudioClient.GetBufferSize");
            var id = typeof(IAudioRenderClient).GUID;
            Check(_client.GetService(ref id, out _render), "IAudioClient.GetService");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private IAudioClient OpenClient()
    {
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var iid = typeof(IMMDeviceEnumerator).GUID;
        Check(CoCreateInstance(ref clsid, 0, 1, ref iid, out var enumerator), nameof(CoCreateInstance));
        try
        {
            Check
            (
                enumerator.GetDefaultAudioEndpoint(0, 1, out var endpoint),
                "IMMDeviceEnumerator.GetDefaultAudioEndpoint"
            );
            try
            {
                iid = typeof(IAudioClient).GUID;
                Check(endpoint.Activate(ref iid, 23, 0, out var client), "IMMDevice.Activate");
                return client;
            }
            finally
            {
                Marshal.ReleaseComObject(endpoint);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private IAudioClient Client => _client ?? throw new ObjectDisposedException(nameof(WasapiDevice));

    private int Padding
    {
        get
        {
            Check(Client.GetCurrentPadding(out var frames), "IAudioClient.GetCurrentPadding");
            return frames;
        }
    }

    internal override int WritableFrames => _capacity - Padding;
    internal override long PlayedFrames => _submitted - Padding;

    internal override void Write(ReadOnlySpan<short> samples)
    {
        var render = _render ?? throw new ObjectDisposedException(nameof(WasapiDevice));
        var frames = samples.Length / 2;
        Check(render.GetBuffer(frames, out var data), "IAudioRenderClient.GetBuffer");
        samples.CopyTo(new Span<short>(data, samples.Length));
        Check(render.ReleaseBuffer(frames, 0), "IAudioRenderClient.ReleaseBuffer");
        _submitted += frames;
    }

    internal override void Start()
    {
        Check(Client.Start(), "IAudioClient.Start");
        _started = true;
    }

    internal override void Stop()
    {
        if (_started)
        {
            Check(Client.Stop(), "IAudioClient.Stop");
            _started = false;
        }
    }

    internal override void Reset()
    {
        Stop();
        Check(Client.Reset(), "IAudioClient.Reset");
        _submitted = 0;
    }

    private void Check(int result, string operation)
    {
        if (result < 0)
        {
            throw new COMException($"{operation}: HRESULT=0x{result:X8} Path={_path}", result);
        }
    }

    /// <summary>先释放渲染服务，再释放创建它的客户端。</summary>
    public override void Dispose()
    {
        if (_started)
        {
            var result = Client.Stop();
            if (result < 0)
            {
                Trace.WriteLine
                    ($"[WasapiDevice][Release] Operation=IAudioClient.Stop HRESULT=0x{result:X8} Path={_path}");
            }

            _started = false;
        }

        if (_render != null)
        {
            Marshal.ReleaseComObject(_render);
            _render = null;
        }

        if (_client != null)
        {
            Marshal.ReleaseComObject(_client);
            _client = null;
        }

        if (_initializedCom)
        {
            CoUninitialize();
            _initializedCom = false;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance
        (ref Guid clsid, nint outer, uint context, ref Guid iid, out IMMDeviceEnumerator enumerator);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int flow, uint mask, out nint devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint context, nint parameters, out IAudioClient client);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int mode, uint flags, long duration, long periodicity, WaveFormat* format, Guid* session);

        [PreserveSig]
        int GetBufferSize(out int frames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out int frames);

        [PreserveSig]
        int IsFormatSupported(int mode, WaveFormat* format, out nint closest);

        [PreserveSig]
        int GetMixFormat(out nint format);

        [PreserveSig]
        int GetDevicePeriod(out long normal, out long minimum);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(nint handle);

        [PreserveSig]
        int GetService(ref Guid iid, out IAudioRenderClient render);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig]
        int GetBuffer(int frames, out short* data);

        [PreserveSig]
        int ReleaseBuffer(int frames, uint flags);
    }
}
