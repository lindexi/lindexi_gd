#if MF_EVR_FAILURE_TEST
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace MediaFoundation.Core;

/// <summary>仅开发验证：检查直接 MP4 媒体源能否在不使用 EVR 的情况下输出解码样本。</summary>
public static class DirectMp4DecodeProbe
{
    /// <summary>解码首个 RGB32 视频样本和 PCM 音频样本，并记录各阶段。</summary>
    public static async Task RunAsync(Uri source, Action<string> log, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(log);
        if (!source.IsAbsoluteUri || !source.IsFile) throw new ArgumentException(SR.Current.AbsoluteUriRequired, nameof(source));
        token.ThrowIfCancellationRequested();
        PInvoke.MFStartup(PInvoke.MF_VERSION, 0).ThrowOnFailure();
        try
        {
            var result = await Mp4SourceHandler.OpenAsync(source.LocalPath);
            log("PASS direct MP4 handler returned IMFMediaSource");
            Decode(result, log, token);
        }
        finally { PInvoke.MFShutdown(); }
    }

    private static unsafe void Decode(nint address, Action<string> log, CancellationToken token)
    {
        var source = (IMFMediaSource*)address;
        IMFSourceReader* reader = null;
        IMFAttributes* options = null;
        string stage = "MFCreateAttributes";
        try
        {
            PInvoke.MFCreateAttributes(&options, 3).ThrowOnFailure();
            options->SetUINT32(PInvoke.MF_SOURCE_READER_DISABLE_DXVA, 1).ThrowOnFailure();
            options->SetUINT32(PInvoke.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 0).ThrowOnFailure();
            options->SetUINT32(PInvoke.MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1).ThrowOnFailure();
            stage = "MFCreateSourceReaderFromMediaSource";
            PInvoke.MFCreateSourceReaderFromMediaSource(source, options, &reader).ThrowOnFailure();
            log($"PASS {stage}");
            uint video = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_FIRST_VIDEO_STREAM);
            uint audio = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_FIRST_AUDIO_STREAM);
            uint all = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_ALL_STREAMS);
            stage = "IMFSourceReader.SetStreamSelection";
            reader->SetStreamSelection(all, false).ThrowOnFailure();
            reader->SetStreamSelection(video, true).ThrowOnFailure();
            reader->SetStreamSelection(audio, true).ThrowOnFailure();
            stage = "IMFSourceReader.SetCurrentMediaType(RGB32)";
            SetOutput(reader, video, PInvoke.MFMediaType_Video, PInvoke.MFVideoFormat_RGB32);
            stage = "IMFSourceReader.SetCurrentMediaType(PCM)";
            SetOutput(reader, audio, PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_PCM);
            stage = "IMFSourceReader.ReadSample(RGB32)";
            ReadSample(reader, video, "RGB32", log, token);
            stage = "IMFSourceReader.ReadSample(PCM)";
            ReadSample(reader, audio, "PCM", log, token);
        }
        catch (COMException error)
        {
            log($"FAIL stage={stage} HRESULT=0x{error.HResult:X8}");
            throw;
        }
        finally
        {
            if (reader != null) reader->Release();
            else source->Shutdown();
            if (options != null) options->Release();
            source->Release();
        }
    }

    private static unsafe void SetOutput(IMFSourceReader* reader, uint stream, Guid major, Guid subtype)
    {
        IMFMediaType* type = null;
        PInvoke.MFCreateMediaType(&type).ThrowOnFailure();
        try
        {
            type->SetGUID(PInvoke.MF_MT_MAJOR_TYPE, major).ThrowOnFailure();
            type->SetGUID(PInvoke.MF_MT_SUBTYPE, subtype).ThrowOnFailure();
            reader->SetCurrentMediaType(stream, null, type).ThrowOnFailure();
        }
        finally { type->Release(); }
    }

    private static unsafe void ReadSample(IMFSourceReader* reader, uint stream, string format, Action<string> log, CancellationToken token)
    {
        for (int i = 0; i < 64; i++)
        {
            token.ThrowIfCancellationRequested();
            IMFSample* sample = null;
            uint flags = 0;
            long timestamp = 0;
            try
            {
                reader->ReadSample(stream, 0, null, &flags, &timestamp, &sample).ThrowOnFailure();
                if (sample != null)
                {
                    uint bytes = 0;
                    sample->GetTotalLength(&bytes).ThrowOnFailure();
                    if (bytes > 0)
                    {
                        log($"PASS sample format={format} bytes={bytes} timestamp100ns={timestamp}");
                        return;
                    }
                }
                if ((flags & (uint)MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0) break;
            }
            finally { if (sample != null) sample->Release(); }
        }
        throw new InvalidDataException($"No decoded {format} sample.");
    }
}
#endif
