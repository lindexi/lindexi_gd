using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace FFmpeg.Core;

internal sealed unsafe class LocalMediaInput : IDisposable
{
    private const int IoError = 5;
    private const int AccessDenied = 13;
    private readonly avio_alloc_context_read_packet _read;
    private readonly avio_alloc_context_seek _seek;
    private readonly FileStream _file;
    private Exception? _callbackFailure;
    private AVIOContext* _io;
    private AVFormatContext* _context;

    internal LocalMediaInput(string path)
    {
        _read = Read;
        _seek = Seek;
        _file = LocalMediaFile.Open(path, out string fullPath);
        string stage = "native.resolve";
        string source = "unresolved";
        try
        {
            source = FFmpegNativeLibrary.Initialize();
            stage = "av_malloc";
            const int bufferSize = 32 * 1024;
            var buffer = (byte*)ffmpeg.av_malloc(bufferSize);
            stage = "avio_alloc_context";
            if (buffer == null) throw new OutOfMemoryException();
            try
            {
                _io = ffmpeg.avio_alloc_context(buffer, bufferSize, 0, null, _read, null, _seek);
                if (_io == null) throw new OutOfMemoryException();
            }
            finally
            {
                if (_io == null) ffmpeg.av_free(buffer);
            }

            // Probe with a name only as a format hint. Never let a playlist, script or image sequence run its header reader.
            FFmpegNativeLibrary.TraceVersion(source);
            stage = "av_probe_input_buffer2";
            var hint = "input" + Path.GetExtension(fullPath);
            AVInputFormat* format = null;
            int score = ffmpeg.av_probe_input_buffer2(_io, &format, hint, null, 0, 0);
            Check(score, stage, "media probe");
            if (Marshal.PtrToStringUTF8((nint)format->name) == "image2")
            {
                // Discard the sequence-demuxer hint and allow signature-based single-image pipe demuxers.
                ffmpeg.avio_flush(_io);
                long position = ffmpeg.avio_seek(_io, 0, 0);
                ThrowCallbackFailure("avio_seek", position);
                if (position < 0)
                {
                    Trace.TraceError("FFmpeg input.avio_seek: result={0} purpose=probe-rewind", position);
                    throw new IOException("Could not rewind the media input.");
                }
                format = null;
                hint = "input";
                score = ffmpeg.av_probe_input_buffer2(_io, &format, hint, null, 0, 0);
                Check(score, stage, "media probe");
            }
            stage = "demuxer-policy";
            var name = Marshal.PtrToStringUTF8((nint)format->name);
            Trace.TraceInformation("FFmpeg input.probe: demuxer={0} score={1}", name, score);
            if ((format->flags & ffmpeg.AVFMT_NOFILE) != 0 || name is "hls" or "dash" or "concat" or "sdp" or
                "rtsp" or "sap" or "smoothstreaming" or "avisynth" or "vapoursynth" or "image2")
            {
                Trace.TraceWarning("FFmpeg input.demuxer-policy: reason=blocked-demuxer demuxer={0} flags=0x{1:X}", name, format->flags);
                throw new NotSupportedException("External media references, playlists, scripts and image sequences are not supported.");
            }

            stage = "avformat_alloc_context";
            var context = ffmpeg.avformat_alloc_context();
            if (context == null) throw new OutOfMemoryException();
            context->pb = _io;
            context->flags |= ffmpeg.AVFMT_FLAG_CUSTOM_IO;
            // The URL is never used; avoid reverse-P/Invoke string marshalling.
            context->io_open.Pointer = (nint)(delegate* unmanaged[Cdecl]<AVFormatContext*, AVIOContext**, byte*, int, AVDictionary**, int>)&DenyOpen;
            AVDictionary* options = null;
            try
            {
                _context = context;
                // A nonempty list matching no real protocol also blocks demuxers that use protocol I/O directly.
                stage = "av_dict_set(protocol_whitelist)";
                Check(ffmpeg.av_dict_set(&options, "protocol_whitelist", "none", 0), stage, "protocol policy");
                stage = "avformat_open_input";
                int result = ffmpeg.avformat_open_input(&context, hint, format, &options);
                _context = context;
                Check(result, stage, "media open");
                stage = "avformat_find_stream_info";
                Check(ffmpeg.avformat_find_stream_info(context, null), stage, "stream probe");
                Trace.TraceInformation("FFmpeg input.stream-info: demuxer={0} streams={1} durationUs={2} bitrate={3}",
                    name, context->nb_streams, context->duration, context->bit_rate);
                for (uint i = 0; i < context->nb_streams; i++)
                {
                    var stream = context->streams[i];
                    if (stream->codecpar->codec_type is not (AVMediaType.AVMEDIA_TYPE_VIDEO or AVMediaType.AVMEDIA_TYPE_AUDIO))
                        stream->discard = AVDiscard.AVDISCARD_ALL;
                }
            }
            finally { ffmpeg.av_dict_free(&options); }
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Trace.TraceError("FFmpeg input.{0}: source={1} exception={2} hresult=0x{3:X8}",
                stage, source, error.GetType().Name, error.HResult);
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, Dispose);
            if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
            throw;
        }
    }

    internal AVFormatContext* Context
    {
        get
        {
            ObjectDisposedException.ThrowIf(_context == null, this);
            return _context;
        }
    }

    internal int ReadPacket(AVPacket* packet)
    {
        int result = ffmpeg.av_read_frame(Context, packet);
        if (_callbackFailure != null && result >= 0) ffmpeg.av_packet_unref(packet);
        ThrowCallbackFailure("av_read_frame", result);
        return result;
    }

    internal int SeekFrame(int stream, long timestamp)
    {
        int result = ffmpeg.av_seek_frame(Context, stream, timestamp, ffmpeg.AVSEEK_FLAG_BACKWARD);
        ThrowCallbackFailure("av_seek_frame", result);
        return result;
    }

    internal int FindVideo(out AVCodec* decoder)
    {
        int best = FindBest(AVMediaType.AVMEDIA_TYPE_VIDEO, -1, out decoder);
        const int artwork = ffmpeg.AV_DISPOSITION_ATTACHED_PIC | ffmpeg.AV_DISPOSITION_TIMED_THUMBNAILS;
        if (best < 0 || (_context->streams[best]->disposition & artwork) == 0) return best;
        // Cover art is not a video track. Find a decodable ordinary track if FFmpeg ranked artwork first.
        best = -1;
        decoder = null;
        for (uint i = 0; i < _context->nb_streams; i++)
        {
            var stream = _context->streams[i];
            if (stream->codecpar->codec_type != AVMediaType.AVMEDIA_TYPE_VIDEO || (stream->disposition & artwork) != 0)
                continue;
            var candidate = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
            if (candidate == null) continue;
            if (best >= 0 && (stream->disposition & ffmpeg.AV_DISPOSITION_DEFAULT) == 0) continue;
            decoder = candidate;
            best = (int)i;
            if ((stream->disposition & ffmpeg.AV_DISPOSITION_DEFAULT) != 0) break;
        }
        return best;
    }

    internal int FindAudio(out AVCodec* decoder)
    {
        int video = FindVideo(out _);
        int audio = FindBest(AVMediaType.AVMEDIA_TYPE_AUDIO, video, out decoder);
        return audio < 0 && video >= 0 ? FindBest(AVMediaType.AVMEDIA_TYPE_AUDIO, -1, out decoder) : audio;
    }

    internal TimeSpan GetDuration(AVStream* stream)
    {
        long duration = Context->duration;
        return duration > 0 ? TimeSpan.FromMicroseconds(duration)
            : stream->duration > 0 ? TimeSpan.FromSeconds(stream->duration * ffmpeg.av_q2d(stream->time_base)) : TimeSpan.Zero;
    }

    private int FindBest(AVMediaType type, int relatedStream, out AVCodec* decoder)
    {
        AVCodec* codec = null;
        int index = ffmpeg.av_find_best_stream(Context, type, -1, relatedStream, &codec, 0);
        if (index < 0 && index != ffmpeg.AVERROR_STREAM_NOT_FOUND && index != ffmpeg.AVERROR_DECODER_NOT_FOUND)
            Check(index, "av_find_best_stream", "stream selection");
        decoder = codec;
        return index;
    }

    public void Dispose()
    {
        Exception? failure = null;
        ExceptionBoundary.Capture(ref failure, CloseInput);
        ExceptionBoundary.Capture(ref failure, FreeIo);
        ExceptionBoundary.Capture(ref failure, _file.Dispose);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    private void CloseInput()
    {
        var context = _context;
        _context = null;
        if (context != null) ffmpeg.avformat_close_input(&context);
        ThrowCallbackFailure("avformat_close_input");
    }

    private void FreeIo()
    {
        var io = _io;
        _io = null;
        if (io != null)
        {
            // Probing can replace the AVIO buffer, so free the current pointer, not the original allocation.
            ffmpeg.av_free(io->buffer);
            ffmpeg.avio_context_free(&io);
        }
    }


    private int Read(void* opaque, byte* buffer, int size)
    {
        try
        {
            int count = _file.Read(new Span<byte>(buffer, size));
            return count == 0 ? ffmpeg.AVERROR_EOF : count;
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            _callbackFailure ??= error;
            return -IoError;
        }
    }

    private long Seek(void* opaque, long offset, int whence)
    {
        try
        {
            whence &= ~ffmpeg.AVSEEK_FORCE;
            if (whence == ffmpeg.AVSEEK_SIZE) return _file.Length;
            if (whence is < 0 or > 2) return -ffmpeg.EINVAL;
            return _file.Seek(offset, (SeekOrigin)whence);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            _callbackFailure ??= error;
            return error is ArgumentOutOfRangeException ? -ffmpeg.EINVAL : -IoError;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DenyOpen(AVFormatContext* context, AVIOContext** io, byte* url, int flags, AVDictionary** options)
        => -AccessDenied;

    private void ThrowCallbackFailure(string stage, long? result = null)
    {
        var error = _callbackFailure;
        _callbackFailure = null;
        if (error != null)
            Trace.TraceError("FFmpeg input.{0}: result={1} callbackException={2} hresult=0x{3:X8}",
                stage, result, error.GetType().Name, error.HResult);
        ExceptionBoundary.ThrowIfAny(error);
    }

    private void Check(int result, string stage, string operation)
    {
        ThrowCallbackFailure(stage, result);
        if (result >= 0) return;
        Trace.TraceError("FFmpeg input.{0}: result={1}", stage, result);
        if (result == ffmpeg.AVERROR(ffmpeg.ENOMEM)) throw new OutOfMemoryException(operation);
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        throw new InvalidDataException($"{operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result})");
    }
}
