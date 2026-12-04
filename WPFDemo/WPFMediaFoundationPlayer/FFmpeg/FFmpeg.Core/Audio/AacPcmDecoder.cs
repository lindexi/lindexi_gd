using System.Diagnostics;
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

    private short[] _converted = new short[16_384 * Channels];
    private readonly LocalMediaInput _media;
    private readonly bool _fromBeginning;
    private AVFormatContext* _input => _media.Context;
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
        ArgumentOutOfRangeException.ThrowIfLessThan(startPosition, TimeSpan.Zero);
        _fromBeginning = startPosition == TimeSpan.Zero;
        _media = new LocalMediaInput(path);
        try
        {
            _streamIndex = _media.FindAudio(out var codec);
            if (_streamIndex < 0)
            {
                Trace.TraceInformation("FFmpeg audio.select: no-decodable-stream result={0}", _streamIndex);
                IsFinished = true;
                Dispose();
                return;
            }
            var stream = _input->streams[_streamIndex];
            var parameters = stream->codecpar;
            Trace.TraceInformation("FFmpeg audio.select: index={0} codec={1} decoder={2} sampleRate={3} channels={4} sampleFormat={5} profile={6} timeBase={7}/{8}",
                _streamIndex, parameters->codec_id, Marshal.PtrToStringUTF8((nint)codec->name), parameters->sample_rate,
                parameters->ch_layout.nb_channels, (AVSampleFormat)parameters->format, parameters->profile, stream->time_base.num, stream->time_base.den);
            Duration = _media.GetDuration(stream);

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

            // Decoder overlap and the resampling filter need samples before the requested starting point.
            long preroll = _targetFrame - SampleRate / 10;
            if (preroll > streamStart)
            {
                long seekTimestamp = ffmpeg.av_rescale_q(preroll, s_sampleTimeBase, _timeBase);
                Check(_media.SeekFrame(_streamIndex, seekTimestamp), nameof(ffmpeg.av_seek_frame));
                _seekFrame = preroll;
            }
            HasAudio = true;
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, Dispose);
            if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
            throw;
        }
    }

    internal bool HasAudio { get; }
    internal TimeSpan Duration { get; }
    internal bool IsFinished { get; private set; }

    internal int Read(Span<short> destination, ref int work)
    {
        if (!HasAudio) return 0;
        ObjectDisposedException.ThrowIf(_codec == null, this);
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
            if (!_hasPcmTimestamp && _fromBeginning)
            {
                Trace.TraceError("FFmpeg audio.avcodec_receive_frame: result={0} reason=eof-before-first-frame", result);
                throw new InvalidDataException("FFmpeg did not decode an audio frame.");
            }
            _codecFinished = true;
            return;
        }
        if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _draining)
            Check(result, nameof(ffmpeg.avcodec_receive_frame));

        result = _media.ReadPacket(_packet);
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
            throw new InvalidDataException($"FFmpeg reported audio frame errors: {_frame->decode_error_flags}.");

        var layout = IntPtr.Size == 4 ? &((FrameTail*)&_frame->opaque_ref)->ChannelLayout : &_frame->ch_layout;
        AVChannelLayout defaultLayout = default;
        if (layout->order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC && layout->nb_channels > 0)
        {
            ffmpeg.av_channel_layout_default(&defaultLayout, layout->nb_channels);
            layout = &defaultLayout;
        }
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
                throw new NotSupportedException("Changes to the audio sample format during playback are not supported.");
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
        int upperBound = ffmpeg.swr_get_out_samples(_resampler, inputFrames);
        Check(upperBound, nameof(ffmpeg.swr_get_out_samples));
        if (upperBound > SampleRate * 10) throw new InvalidDataException("Audio frame exceeds the PCM buffer limit.");
        if (upperBound > _converted.Length / Channels) _converted = new short[upperBound * Channels];
        int capacity = _converted.Length / Channels;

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
        Exception? failure = null;
        ExceptionBoundary.Capture(ref failure, FreeDecoder);
        ExceptionBoundary.Capture(ref failure, _media.Dispose);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    private void FreeDecoder()
    {
        var resampler = _resampler;
        var frame = _frame;
        var packet = _packet;
        var codec = _codec;
        _resampler = null;
        _frame = null;
        _packet = null;
        _codec = null;
        if (resampler != null) ffmpeg.swr_free(&resampler);
        fixed (AVChannelLayout* source = &_sourceLayout)
        {
            if (source->nb_channels != 0) ffmpeg.av_channel_layout_uninit(source);
        }
        if (frame != null) ffmpeg.av_frame_free(&frame);
        if (packet != null) ffmpeg.av_packet_free(&packet);
        if (codec != null) ffmpeg.avcodec_free_context(&codec);
    }

    private long ToPcmFrame(long timestamp) => ffmpeg.av_rescale_q(timestamp, _timeBase, s_sampleTimeBase);

    private static void Check(int result, string operation)
    {
        if (result >= 0) return;
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        var context = $"{operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result})";
        Trace.TraceError("FFmpeg audio.decode: {0}", context);
        throw new InvalidOperationException(context);
    }
}
