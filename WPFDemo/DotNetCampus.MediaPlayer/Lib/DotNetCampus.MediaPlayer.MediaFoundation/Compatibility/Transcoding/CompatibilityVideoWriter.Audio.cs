using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

internal sealed partial class CompatibilityVideoWriter
{
    private sealed class BackgroundAudio : IDisposable
    {
        private const uint FirstAudioStream = 0xFFFFFFFD;
        private const uint AllStreams = 0xFFFFFFFE;
        private const uint SampleRate = 44100;
        private const uint BlockSize = 4;
        private static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
        private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
        private static readonly Guid Aac = new("00001610-0000-0010-8000-00AA00389B71");
        private static readonly Guid Channels = new("37E48BF5-645E-4C5B-89DE-ADA9E29B696A");
        private static readonly Guid SamplesPerSecond = new("5FAEEAE7-0290-4C31-9E8A-C534F68D9DBA");
        private static readonly Guid BitsPerSample = new("F2DEB57F-40FA-4764-AA33-ED4F2D1FF669");
        private static readonly Guid BlockAlignment = new("322DE230-9EEB-43BD-AB7A-FF412251541D");
        private static readonly Guid BytesPerSecond = new("1AAB75C8-CFEF-451C-AB95-AC034B8E1731");

        private readonly IMFSourceReader _reader;
        private IMFSample? _pending;
        private uint _pendingFrames;
        private uint _stream;
        private long _framesWritten;
        private bool _endOfStream;

        private BackgroundAudio(IMFSourceReader reader) => _reader = reader;

        internal static BackgroundAudio? TryOpen(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            if (!File.Exists(path))
            {
                Trace.WriteLine($"[CompatibilityVideoWriter][SkipMissingAudio] Path={path}");
                return null;
            }

            // 添加音轨不可撤销，先确认能够解码出实际的 PCM 数据。
            BackgroundAudio? audio = null;
            try
            {
                Check
                (
                    MFCreateSourceReaderFromURL(Path.GetFullPath(path), 0, out var reader),
                    nameof(MFCreateSourceReaderFromURL)
                );
                audio = new BackgroundAudio(reader);
                Check(reader.SetStreamSelection(AllStreams, 0), "DeselectStreams");
                Check(reader.SetStreamSelection(FirstAudioStream, 1), "SelectAudioStream");
                Check(MFCreateMediaType(out var pcm), nameof(MFCreateMediaType));
                try
                {
                    ConfigureType(pcm, Pcm);
                    Check(reader.SetCurrentMediaType(FirstAudioStream, 0, pcm), "SetPcmMediaType");
                }
                finally
                {
                    Marshal.ReleaseComObject(pcm);
                }

                if (audio.ReadNext())
                {
                    var ready = audio;
                    audio = null;
                    return ready;
                }

                Trace.WriteLine($"[CompatibilityVideoWriter][SkipEmptyAudio] Path={path}");
                return null;
            }
            catch (COMException error)
            {
                Trace.WriteLine($"[CompatibilityVideoWriter][SkipUnsupportedAudio] Path={path} {error}");
                return null;
            }
            finally
            {
                audio?.Dispose();
            }
        }

        internal void Configure(IMFSinkWriter writer)
        {
            Check(MFCreateMediaType(out var output), nameof(MFCreateMediaType));
            try
            {
                ConfigureType(output, Aac);
                Check(writer.AddStream(output, out _stream), "AddAudioStream");
            }
            finally
            {
                Marshal.ReleaseComObject(output);
            }

            Check(_reader.GetCurrentMediaType(FirstAudioStream, out var input), "GetPcmMediaType");
            try
            {
                Check(writer.SetInputMediaType(_stream, input, 0), "SetAudioInputMediaType");
            }
            finally
            {
                Marshal.ReleaseComObject(input);
            }
        }

        private static void ConfigureType(IMFMediaType type, Guid format)
        {
            Check(type.SetGUID(MajorType, Audio), "SetAudioMajorType");
            Check(type.SetGUID(Subtype, format), "SetAudioSubtype");
            Check(type.SetUINT32(Channels, 2), "SetAudioChannels");
            Check(type.SetUINT32(SamplesPerSecond, SampleRate), "SetAudioSampleRate");
            Check(type.SetUINT32(BitsPerSample, 16), "SetAudioBitsPerSample");
            if (format == Pcm)
            {
                Check(type.SetUINT32(BlockAlignment, BlockSize), "SetPcmBlockAlignment");
            }

            Check
            (
                type.SetUINT32(BytesPerSecond, format == Pcm ? SampleRate * BlockSize : 16000u),
                "SetAudioBytesPerSecond"
            );
        }

        private bool ReadNext()
        {
            const uint error = 0x1, end = 0x2, currentTypeChanged = 0x20;
            while (!_endOfStream)
            {
                Check
                (
                    _reader.ReadSample(FirstAudioStream, 0, out _, out uint flags, out _, out _pending),
                    "ReadAudioSample"
                );
                if ((flags & (error | currentTypeChanged)) != 0)
                {
                    throw new COMException($"[CompatibilityVideoWriter][ReadAudioSample] Flags=0x{flags:X8}");
                }

                _endOfStream = (flags & end) != 0;
                if (_pending is null)
                {
                    continue;
                }

                Check(_pending.GetTotalLength(out uint size), "GetAudioSampleLength");
                if (size % BlockSize != 0)
                {
                    throw new COMException($"[CompatibilityVideoWriter][ReadAudioSample] InvalidPcmLength={size}");
                }

                _pendingFrames = size / BlockSize;
                if (_pendingFrames > 0)
                {
                    return true;
                }

                ReleasePending();
            }

            return false;
        }

        internal void WriteUntil(IMFSinkWriter writer, long videoEnd, bool final = false)
        {
            // 按累计采样帧数换算时间，避免每个 MP3 块独立取整引起漂移。
            long limit = (long)((Int128)videoEnd * SampleRate / TimeSpan.TicksPerSecond);
            while (_framesWritten < limit && (_pending is not null || ReadNext()))
            {
                uint count = (uint)Math.Min(_pendingFrames, limit - _framesWritten);
                if (count < _pendingFrames && !final)
                {
                    return;
                }

                var sample = _pending!;
                if (count < _pendingFrames)
                {
                    Check(sample.ConvertToContiguousBuffer(out var buffer), "GetFinalAudioBuffer");
                    try
                    {
                        Check(buffer.SetCurrentLength(count * BlockSize), "TrimFinalAudioBuffer");
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(buffer);
                    }
                }

                long start = ToTicks(_framesWritten);
                long end = ToTicks(_framesWritten + count);
                Check(sample.SetSampleTime(start), "SetAudioSampleTime");
                Check(sample.SetSampleDuration(end - start), "SetAudioSampleDuration");
                Check(writer.WriteSample(_stream, sample), "WriteAudioSample");
                _framesWritten += count;
                ReleasePending();
            }
        }

        private static long ToTicks(long frames) => (long)((Int128)frames * TimeSpan.TicksPerSecond / SampleRate);

        private void ReleasePending()
        {
            if (_pending is null)
            {
                return;
            }

            Marshal.ReleaseComObject(_pending);
            _pending = null;
        }

        /// <summary>在关闭 Media Foundation 之前释放预读样本和解码器。</summary>
        public void Dispose()
        {
            ReleasePending();
            Marshal.ReleaseComObject(_reader);
        }
    }

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out IMFSourceReader reader);

    [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig]
        int GetStreamSelection(uint stream, out int selected);

        [PreserveSig]
        int SetStreamSelection(uint stream, int selected);

        [PreserveSig]
        int GetNativeMediaType(uint stream, uint index, out IMFMediaType type);

        [PreserveSig]
        int GetCurrentMediaType(uint stream, out IMFMediaType type);

        [PreserveSig]
        int SetCurrentMediaType(uint stream, nint reserved, IMFMediaType type);

        [PreserveSig]
        int SetCurrentPosition(in Guid format, nint position);

        [PreserveSig]
        int ReadSample
        (
            uint stream, uint control, out uint actualStream, out uint flags, out long timestamp, out IMFSample? sample
        );
    }
}
