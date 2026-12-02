using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace FFmpeg.Core;

internal sealed unsafe class AacPcmDecoder : IDisposable
{
    internal const int SampleRate = 48_000;
    internal const int Channels = 2;
    private static readonly AVRational s_sampleTimeBase = new() { num = 1, den = SampleRate };
    private static readonly AVRational s_tickTimeBase = new() { num = 1, den = (int)TimeSpan.TicksPerSecond };
    private static readonly AVRational s_microsecondTimeBase = new() { num = 1, den = ffmpeg.AV_TIME_BASE };

    private readonly short[] _converted = new short[16_384 * Channels];
    private AVFormatContext* _input;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private SwrContext* _resampler;
    private AVChannelLayout _sourceLayout;
    private AVRational _timeBase;
    private int _streamIndex;
    private int _sourceRate;
    private int _sourceFormat;
    private long _targetFrame;
    private long _seekFrame;
    private long _nextPcmFrame;
    private long _readFrame;
    private long _blockStart;
    private int _blockFrames;
    private int _blockOffset;
    private bool _hasPcmTimestamp;
    private bool _draining;
    private bool _codecFinished;

    internal AacPcmDecoder(string path, TimeSpan startPosition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(startPosition, TimeSpan.Zero);
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Only local MP4 files are supported.");
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException(null, path);

        var nativeDirectory = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (!File.Exists(Path.Combine(nativeDirectory, "avcodec-61.dll")))
            throw new DllNotFoundException($"FFmpeg 7.1 x86 DLLs not found: {nativeDirectory}");
        ffmpeg.RootPath = nativeDirectory;

        try
        {
            var format = ffmpeg.av_find_input_format("mov");
            if (format == null) throw new NotSupportedException("FFmpeg MOV/MP4 demuxer is unavailable.");
            AVFormatContext* input = null;
            int result = ffmpeg.avformat_open_input(&input, path, format, null);
            _input = input;
            Check(result, nameof(ffmpeg.avformat_open_input));
            _streamIndex = ffmpeg.av_find_best_stream(_input, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            if (_streamIndex == ffmpeg.AVERROR_STREAM_NOT_FOUND)
            {
                IsFinished = true;
                Dispose();
                return;
            }
            Check(_streamIndex, nameof(ffmpeg.av_find_best_stream));
            var stream = _input->streams[_streamIndex];
            if (stream->codecpar->codec_id != AVCodecID.AV_CODEC_ID_AAC)
                throw new NotSupportedException("Only AAC audio is supported.");
            var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_AAC);
            if (codec == null) throw new NotSupportedException("FFmpeg AAC decoder is unavailable.");

            _codec = ffmpeg.avcodec_alloc_context3(codec);
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            if (_codec == null || _packet == null || _frame == null) throw new OutOfMemoryException();
            Check(ffmpeg.avcodec_parameters_to_context(_codec, stream->codecpar), nameof(ffmpeg.avcodec_parameters_to_context));
            _timeBase = stream->time_base;
            _codec->pkt_timebase = _timeBase;
            Check(ffmpeg.avcodec_open2(_codec, codec, null), nameof(ffmpeg.avcodec_open2));

            long origin = _input->start_time != ffmpeg.AV_NOPTS_VALUE
                ? ffmpeg.av_rescale_q(_input->start_time, s_microsecondTimeBase, s_sampleTimeBase)
                : stream->start_time != ffmpeg.AV_NOPTS_VALUE ? ToPcmFrame(stream->start_time) : 0;
            long streamStart = stream->start_time != ffmpeg.AV_NOPTS_VALUE ? ToPcmFrame(stream->start_time) : origin;
            _targetFrame = checked(origin + ffmpeg.av_rescale_q(startPosition.Ticks, s_tickTimeBase, s_sampleTimeBase));
            _seekFrame = streamStart;

            // AAC overlap and the resampling filter need samples before the requested starting point.
            long preroll = _targetFrame - SampleRate / 10;
            if (preroll > streamStart)
            {
                long seekTimestamp = ffmpeg.av_rescale_q(preroll, s_sampleTimeBase, _timeBase);
                Check(ffmpeg.av_seek_frame(_input, _streamIndex, seekTimestamp, ffmpeg.AVSEEK_FLAG_BACKWARD), nameof(ffmpeg.av_seek_frame));
                _seekFrame = preroll;
            }
            HasAudio = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal bool HasAudio { get; }
    internal bool IsFinished { get; private set; }

    internal int Read(Span<short> destination, ref int work)
    {
        while (!IsFinished)
        {
            if (_blockOffset < _blockFrames)
            {
                long blockPosition = _blockStart + _blockOffset;
                int capacity = destination.Length / Channels;
                if (blockPosition > _readFrame)
                {
                    int silence = (int)Math.Min(capacity, blockPosition - _readFrame);
                    destination[..(silence * Channels)].Clear();
                    _readFrame += silence;
                    return silence;
                }

                int skip = (int)Math.Min(_readFrame - blockPosition, _blockFrames - _blockOffset);
                _blockOffset += skip;
                int frames = Math.Min(capacity, _blockFrames - _blockOffset);
                if (frames > 0)
                {
                    _converted.AsSpan(_blockOffset * Channels, frames * Channels).CopyTo(destination);
                    _blockOffset += frames;
                    _readFrame += frames;
                    return frames;
                }
            }

            if (work == 0) break;
            work--;
            DecodeStep();
        }
        return 0;
    }

    private void DecodeStep()
    {
        if (_codecFinished)
        {
            if (_resampler == null || Convert(null, 0, _nextPcmFrame) == 0) IsFinished = true;
            return;
        }

        int result = ffmpeg.avcodec_receive_frame(_codec, _frame);
        if (result == 0)
        {
            try
            {
                ConvertFrame();
            }
            finally
            {
                ffmpeg.av_frame_unref(_frame);
            }
            return;
        }
        if (result == ffmpeg.AVERROR_EOF)
        {
            _codecFinished = true;
            return;
        }
        if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _draining)
            Check(result, nameof(ffmpeg.avcodec_receive_frame));

        result = ffmpeg.av_read_frame(_input, _packet);
        if (result == ffmpeg.AVERROR_EOF)
        {
            Check(ffmpeg.avcodec_send_packet(_codec, null), "avcodec_send_packet (drain)");
            _draining = true;
            return;
        }
        Check(result, nameof(ffmpeg.av_read_frame));
        try
        {
            if (_packet->stream_index == _streamIndex)
                Check(ffmpeg.avcodec_send_packet(_codec, _packet), nameof(ffmpeg.avcodec_send_packet));
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }
    }

    // AutoGen 7.1 maps AVFrame's size_t crop fields to ulong even on Win32.
    // Start at the 8-byte-aligned opaque_ref so the nested channel layout keeps its native alignment.
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameTail
    {
        internal nint OpaqueReference;
        internal nuint CropTop, CropBottom, CropLeft, CropRight;
        internal nint PrivateReference;
        internal AVChannelLayout ChannelLayout;
    }

    private void ConvertFrame()
    {
        if (_frame->nb_samples == 0) return;
        if (_frame->decode_error_flags != 0)
            throw new InvalidDataException($"FFmpeg reported AAC frame errors: {_frame->decode_error_flags}.");

        var layout = &((FrameTail*)&_frame->opaque_ref)->ChannelLayout;
        fixed (AVChannelLayout* source = &_sourceLayout)
        {
            if (_resampler == null)
            {
                Check(ffmpeg.av_channel_layout_copy(source, layout), nameof(ffmpeg.av_channel_layout_copy));
                _sourceRate = _frame->sample_rate;
                _sourceFormat = _frame->format;
                AVChannelLayout stereo = default;
                ffmpeg.av_channel_layout_default(&stereo, Channels);
                SwrContext* resampler = null;
                int result = ffmpeg.swr_alloc_set_opts2(&resampler, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16, SampleRate,
                    source, (AVSampleFormat)_sourceFormat, _sourceRate, 0, null);
                _resampler = resampler;
                Check(result, nameof(ffmpeg.swr_alloc_set_opts2));
                Check(ffmpeg.swr_init(_resampler), nameof(ffmpeg.swr_init));
            }
            else if (_sourceRate != _frame->sample_rate || _sourceFormat != _frame->format ||
                ffmpeg.av_channel_layout_compare(source, layout) != 0)
            {
                throw new NotSupportedException("Changes to the AAC sample format during playback are not supported.");
            }
        }

        long start = _nextPcmFrame;
        long timestamp = _frame->best_effort_timestamp;
        if (timestamp != ffmpeg.AV_NOPTS_VALUE)
        {
            long timestampStart = checked(ToPcmFrame(timestamp) - _targetFrame - ffmpeg.swr_get_delay(_resampler, SampleRate));
            // Ignore rounding between the stream time base and the resampler's sample clock.
            long tolerance = Math.Max(2, ToPcmFrame(1));
            if (!_hasPcmTimestamp || timestampStart < start - tolerance || timestampStart > start + tolerance)
                start = timestampStart;
        }
        else if (!_hasPcmTimestamp)
        {
            start = _seekFrame - _targetFrame;
        }
        _hasPcmTimestamp = true;
        Convert(_frame->extended_data, _frame->nb_samples, start);
    }

    private int Convert(byte** input, int inputFrames, long start)
    {
        int capacity = _converted.Length / Channels;
        int upperBound = ffmpeg.swr_get_out_samples(_resampler, inputFrames);
        Check(upperBound, nameof(ffmpeg.swr_get_out_samples));
        if (upperBound > capacity) throw new InvalidDataException("AAC resampling exceeds the PCM buffer capacity.");

        fixed (short* pcm = _converted)
        {
            byte* output = (byte*)pcm;
            int frames = ffmpeg.swr_convert(_resampler, &output, capacity, input, inputFrames);
            Check(frames, nameof(ffmpeg.swr_convert));
            _blockStart = start;
            _blockOffset = 0;
            _blockFrames = frames;
            _nextPcmFrame = checked(start + frames);
            return frames;
        }
    }

    public void Dispose()
    {
        var resampler = _resampler;
        var frame = _frame;
        var packet = _packet;
        var codec = _codec;
        var input = _input;
        _resampler = null;
        _frame = null;
        _packet = null;
        _codec = null;
        _input = null;
        if (resampler != null) ffmpeg.swr_free(&resampler);
        fixed (AVChannelLayout* source = &_sourceLayout)
        {
            if (source->nb_channels != 0) ffmpeg.av_channel_layout_uninit(source);
        }
        if (frame != null) ffmpeg.av_frame_free(&frame);
        if (packet != null) ffmpeg.av_packet_free(&packet);
        if (codec != null) ffmpeg.avcodec_free_context(&codec);
        if (input != null) ffmpeg.avformat_close_input(&input);
    }

    private long ToPcmFrame(long timestamp) => ffmpeg.av_rescale_q(timestamp, _timeBase, s_sampleTimeBase);

    private static void Check(int result, string operation)
    {
        if (result >= 0) return;
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        throw new InvalidOperationException($"{operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result})");
    }
}
