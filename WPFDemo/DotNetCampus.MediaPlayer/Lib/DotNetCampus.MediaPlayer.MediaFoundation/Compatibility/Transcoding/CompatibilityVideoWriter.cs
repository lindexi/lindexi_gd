using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

internal sealed partial class CompatibilityVideoWriter : IDisposable
{
    private static readonly Guid MajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    private static readonly Guid Subtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    private static readonly Guid FrameSize = new("1652C33D-D6B2-4012-B834-72030849A37D");
    private static readonly Guid FrameRate = new("C459A2E8-3D2C-4E44-B132-FEE5156C7BB0");
    private static readonly Guid PixelAspectRatio = new("C6376A1E-8D0A-4027-BE45-6D9A0AD39BB6");
    private static readonly Guid InterlaceMode = new("E2724BB8-E676-4806-B4B2-A8D6EFB44CCD");
    private static readonly Guid AverageBitrate = new("20332624-FB0D-4D9E-BD0D-CBF6786C102E");
    private static readonly Guid DefaultStride = new("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
    private static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    private static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

    private readonly int _width;
    private readonly int _height;
    private readonly int _encodedWidth;
    private readonly int _encodedHeight;
    private readonly byte[] _nv12;
    private readonly uint _stream;
    private IMFSinkWriter? _writer;
    private long _nextTime;
    private bool _completed;
    private bool _disposed;

    private readonly BackgroundAudio? _audio;

    internal CompatibilityVideoWriter(string mp4Path, int width, int height, string? mp3Path = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mp4Path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _width = width;
        _height = height;
        checked
        {
            _ = width * height * 4;
            _encodedWidth = width + (width & 1);
            _encodedHeight = height + (height & 1);
            int pixels = _encodedWidth * _encodedHeight;
            _nv12 = new byte[pixels + pixels / 2];
        }

        Check(MFStartup(0x00020070, 0), nameof(MFStartup));
        try
        {
            Check(MFCreateSinkWriterFromURL(mp4Path, 0, 0, out var writer), nameof(MFCreateSinkWriterFromURL));
            _writer = writer;
            _stream = ConfigureStream(writer);
            _audio = BackgroundAudio.TryOpen(mp3Path);
            _audio?.Configure(writer);
            Check(writer.BeginWriting(), nameof(writer.BeginWriting));
            Trace.WriteLine($"[CompatibilityVideoWriter][BeginWriting] Width={_encodedWidth} Height={_encodedHeight}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private uint ConfigureStream(IMFSinkWriter writer)
    {
        Check(MFCreateMediaType(out var output), nameof(MFCreateMediaType));
        try
        {
            ConfigureVideo(output, H264);
            uint bitrate = (uint)Math.Clamp(4L * _encodedWidth * _encodedHeight, 256_000, 40_000_000);
            Check(output.SetUINT32(AverageBitrate, bitrate), "SetAverageBitrate");
            Check(writer.AddStream(output, out uint stream), nameof(writer.AddStream));

            Check(MFCreateMediaType(out var input), nameof(MFCreateMediaType));
            try
            {
                ConfigureVideo(input, Nv12);
                Check(input.SetUINT32(DefaultStride, (uint)_encodedWidth), "SetDefaultStride");
                Check(writer.SetInputMediaType(stream, input, 0), nameof(writer.SetInputMediaType));
                return stream;
            }
            finally
            {
                Marshal.ReleaseComObject(input);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(output);
        }
    }

    private void ConfigureVideo(IMFMediaType type, Guid format)
    {
        static ulong Pack(int high, int low) => ((ulong)high << 32) | (uint)low;

        Check(type.SetGUID(MajorType, Video), "SetMajorType");
        Check(type.SetGUID(Subtype, format), "SetSubtype");
        Check(type.SetUINT32(InterlaceMode, 2), "SetProgressive");
        Check(type.SetUINT64(FrameSize, Pack(_encodedWidth, _encodedHeight)), "SetFrameSize");
        Check(type.SetUINT64(PixelAspectRatio, Pack(1, 1)), "SetPixelAspectRatio");
        // 编码器需要标称帧率，实际播放时间由各个样本决定。
        Check(type.SetUINT64(FrameRate, Pack(30, 1)), "SetFrameRate");
    }

    internal void WriteFrame(byte[] bgra, TimeSpan duration)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException(nameof(Complete));
        }

        ArgumentNullException.ThrowIfNull(bgra);
        ArgumentOutOfRangeException.ThrowIfNotEqual(bgra.Length, _width * _height * 4, nameof(bgra));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        long endTime = checked(_nextTime + duration.Ticks);

        ConvertToNv12(bgra);
        Check(MFCreateSample(out var sample), nameof(MFCreateSample));
        try
        {
            AddFrameBuffer(sample);
            Check(sample.SetSampleTime(_nextTime), nameof(sample.SetSampleTime));
            Check(sample.SetSampleDuration(duration.Ticks), nameof(sample.SetSampleDuration));
            Check(_writer!.WriteSample(_stream, sample), nameof(IMFSinkWriter.WriteSample));
            _nextTime = endTime;
            _audio?.WriteUntil(_writer, endTime);
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
        }
    }

    private void AddFrameBuffer(IMFSample sample)
    {
        uint size = (uint)_nv12.Length;
        Check(MFCreateMemoryBuffer(size, out var buffer), nameof(MFCreateMemoryBuffer));
        try
        {
            Check(buffer.Lock(out var data, out _, out _), nameof(buffer.Lock));
            try
            {
                Marshal.Copy(_nv12, 0, data, _nv12.Length);
            }
            finally
            {
                Check(buffer.Unlock(), nameof(buffer.Unlock));
            }

            Check(buffer.SetCurrentLength(size), nameof(buffer.SetCurrentLength));
            Check(sample.AddBuffer(buffer), nameof(sample.AddBuffer));
        }
        finally
        {
            Marshal.ReleaseComObject(buffer);
        }
    }

    private void ConvertToNv12(byte[] bgra)
    {
        // BT.601 有限范围。NV12 两个平面均自顶向下，每个 2x2 块共享一对 UV。
        int uv = _encodedWidth * _encodedHeight;
        for (int y = 0; y < _encodedHeight; y += 2)
        {
            int top = y * _width * 4;
            int bottom = Math.Min(y + 1, _height - 1) * _width * 4;
            for (int x = 0; x < _encodedWidth; x += 2)
            {
                int left = x * 4;
                int right = Math.Min(x + 1, _width - 1) * 4;
                int index = y * _encodedWidth + x;
                int r = 0, g = 0, b = 0;
                _nv12[index] = Luma(top + left);
                _nv12[index + 1] = Luma(top + right);
                _nv12[index + _encodedWidth] = Luma(bottom + left);
                _nv12[index + _encodedWidth + 1] = Luma(bottom + right);
                _nv12[uv++] = (byte)(128 + ((-38 * r - 74 * g + 112 * b + 512) >> 10));
                _nv12[uv++] = (byte)(128 + ((112 * r - 94 * g - 18 * b + 512) >> 10));

                byte Luma(int offset)
                {
                    int blue = bgra[offset], green = bgra[offset + 1], red = bgra[offset + 2];
                    b += blue;
                    g += green;
                    r += red;
                    return (byte)(16 + ((66 * red + 129 * green + 25 * blue + 128) >> 8));
                }
            }
        }
    }

    internal void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            return;
        }

        _audio?.WriteUntil(_writer!, _nextTime, final: true);
        Check(_writer!.FinalizeWriting(), "Finalize");
        _completed = true;
        Trace.WriteLine($"[CompatibilityVideoWriter][Complete] DurationTicks={_nextTime}");
    }

    /// <summary>释放编码资源；未显式完成时不提交文件。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _audio?.Dispose();
            if (_writer is not null)
            {
                Marshal.ReleaseComObject(_writer);
                _writer = null;
            }
        }
        finally
        {
            int hr = MFShutdown();
            if (hr < 0)
            {
                Trace.WriteLine($"[CompatibilityVideoWriter][MFShutdown] HResult=0x{hr:X8}");
            }
        }
    }

    private static void Check(int hr, string operation)
    {
        if (hr >= 0)
        {
            return;
        }

        string message = $"[CompatibilityVideoWriter][{operation}] HResult=0x{hr:X8}";
        Trace.WriteLine(message);
        throw new COMException(message, hr);
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFShutdown();

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateSinkWriterFromURL
        (string url, nint byteStream, nint attributes, out IMFSinkWriter writer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateMediaType(out IMFMediaType type);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateSample(out IMFSample sample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateMemoryBuffer(uint size, out IMFMediaBuffer buffer);

    [ComImport, Guid("3137F1CD-FE5E-4805-A5D8-FB477448CB3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriter
    {
        [PreserveSig]
        int AddStream(IMFMediaType type, out uint stream);

        [PreserveSig]
        int SetInputMediaType(uint stream, IMFMediaType type, nint parameters);

        [PreserveSig]
        int BeginWriting();

        [PreserveSig]
        int WriteSample(uint stream, IMFSample sample);

        [PreserveSig]
        int SendStreamTick(uint stream, long time);

        [PreserveSig]
        int PlaceMarker(uint stream, nint context);

        [PreserveSig]
        int NotifyEndOfSegment(uint stream);

        [PreserveSig]
        int Flush(uint stream);

        [PreserveSig]
        int FinalizeWriting();
    }

    [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig]
        int Lock(out nint data, out uint capacity, out uint length);

        [PreserveSig]
        int Unlock();

        [PreserveSig]
        int GetCurrentLength(out uint length);

        [PreserveSig]
        int SetCurrentLength(uint length);
    }

    // 按 mfobjects.h 展开 IMFAttributes 的虚表，未使用的指针参数用 nint 表示。
    [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        void GetItem(nint key, nint value);
        void GetItemType(nint key, nint type);
        void CompareItem(nint key, nint value, nint result);
        void Compare(nint other, int match, nint result);
        void GetUINT32(nint key, nint value);
        void GetUINT64(nint key, nint value);
        void GetDouble(nint key, nint value);
        void GetGUID(nint key, nint value);
        void GetStringLength(nint key, nint length);
        void GetString(nint key, nint buffer, uint size, nint length);
        void GetAllocatedString(nint key, nint buffer, nint length);
        void GetBlobSize(nint key, nint size);
        void GetBlob(nint key, nint buffer, uint size, nint length);
        void GetAllocatedBlob(nint key, nint buffer, nint size);
        void GetUnknown(nint key, nint iid, nint value);
        void SetItem(nint key, nint value);
        void DeleteItem(nint key);
        void DeleteAllItems();

        [PreserveSig]
        int SetUINT32(in Guid key, uint value);

        [PreserveSig]
        int SetUINT64(in Guid key, ulong value);

        void SetDouble(nint key, double value);

        [PreserveSig]
        int SetGUID(in Guid key, in Guid value);
    }

    [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        void GetItem(nint key, nint value);
        void GetItemType(nint key, nint type);
        void CompareItem(nint key, nint value, nint result);
        void Compare(nint other, int match, nint result);
        void GetUINT32(nint key, nint value);
        void GetUINT64(nint key, nint value);
        void GetDouble(nint key, nint value);
        void GetGUID(nint key, nint value);
        void GetStringLength(nint key, nint length);
        void GetString(nint key, nint buffer, uint size, nint length);
        void GetAllocatedString(nint key, nint buffer, nint length);
        void GetBlobSize(nint key, nint size);
        void GetBlob(nint key, nint buffer, uint size, nint length);
        void GetAllocatedBlob(nint key, nint buffer, nint size);
        void GetUnknown(nint key, nint iid, nint value);
        void SetItem(nint key, nint value);
        void DeleteItem(nint key);
        void DeleteAllItems();
        void SetUINT32(nint key, uint value);
        void SetUINT64(nint key, ulong value);
        void SetDouble(nint key, double value);
        void SetGUID(nint key, nint value);
        void SetString(nint key, nint value);
        void SetBlob(nint key, nint buffer, uint size);
        void SetUnknown(nint key, nint value);
        void LockStore();
        void UnlockStore();
        void GetCount(out uint count);
        void GetItemByIndex(uint index, nint key, nint value);
        void CopyAllItems(nint destination);
        void GetSampleFlags(out uint flags);
        void SetSampleFlags(uint flags);
        void GetSampleTime(out long time);

        [PreserveSig]
        int SetSampleTime(long time);

        void GetSampleDuration(out long duration);

        [PreserveSig]
        int SetSampleDuration(long duration);

        void GetBufferCount(out uint count);
        void GetBufferByIndex(uint index, out IMFMediaBuffer buffer);

        [PreserveSig]
        int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);

        [PreserveSig]
        int AddBuffer(IMFMediaBuffer buffer);

        void RemoveBufferByIndex(uint index);
        void RemoveAllBuffers();

        [PreserveSig]
        int GetTotalLength(out uint length);
    }
}
