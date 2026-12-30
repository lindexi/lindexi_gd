using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

/// <summary>独占音轨输入和解码资源，按定位点对齐双声道 PCM。</summary>
internal sealed unsafe class AudioDecoder : IDisposable
{
    private const int Rate = AudioDevice.Rate;
    private static readonly AVRational SampleBase = new() { num = 1, den = Rate };
    private static readonly AVRational ContainerBase = new() { num = 1, den = ffmpeg.AV_TIME_BASE };
    private static readonly AVRational TickBase = new() { num = 1, den = (int)TimeSpan.TicksPerSecond };

    private readonly string _path;
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private SwrContext* _resampler;
    private AVChannelLayout _layout;
    private int _inputRate;
    private int _inputFormat;
    private readonly AVRational _timeBase;
    private readonly long _origin;
    private readonly long _streamStart;
    private bool _draining;
    private bool _decoderEnded;
    private int _invalidAttempts;
    private short[] _pcm = [];
    private int _offset;
    private int _available;
    private long _pcmStart;

    internal AudioDecoder(string path)
    {
        _path = path;
        try
        {
            OpenInput(Path.GetFullPath(path));
            Check(ffmpeg.avformat_find_stream_info(_format, null), nameof(ffmpeg.avformat_find_stream_info));
            AVCodec* decoder = null;
            StreamIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, &decoder, 0);
            if (StreamIndex < 0)
            {
                throw new ExternalException
                    ($"av_find_best_stream: AVMEDIA_TYPE_AUDIO Code={StreamIndex} Path={path}", StreamIndex);
            }

            var stream = _format->streams[StreamIndex];
            _timeBase = stream->time_base;
            var hasStart = stream->start_time != ffmpeg.AV_NOPTS_VALUE;
            var streamStart = hasStart ? ToSamples(stream->start_time) : 0;
            _origin = _format->start_time != ffmpeg.AV_NOPTS_VALUE
                ? ffmpeg.av_rescale_q(_format->start_time, ContainerBase, SampleBase)
                : streamStart;
            _streamStart = hasStart ? streamStart - _origin : 0;
            _pcmStart = _streamStart;
            if (_format->duration > 0)
            {
                Duration = TimeSpan.FromTicks(ffmpeg.av_rescale_q(_format->duration, ContainerBase, TickBase));
            }
            else if (stream->duration > 0)
            {
                Duration = TimeSpan.FromTicks
                    (ffmpeg.av_rescale_q(_streamStart + ToSamples(stream->duration), SampleBase, TickBase));
            }

            _codec = ffmpeg.avcodec_alloc_context3(decoder);
            RequirePointer(_codec, nameof(ffmpeg.avcodec_alloc_context3));
            Check
            (
                ffmpeg.avcodec_parameters_to_context(_codec, stream->codecpar),
                nameof(ffmpeg.avcodec_parameters_to_context)
            );
            _codec->pkt_timebase = _timeBase;
            Check(ffmpeg.avcodec_open2(_codec, decoder, null), nameof(ffmpeg.avcodec_open2));
            _packet = ffmpeg.av_packet_alloc();
            RequirePointer(_packet, nameof(ffmpeg.av_packet_alloc));
            _frame = ffmpeg.av_frame_alloc();
            RequirePointer(_frame, nameof(ffmpeg.av_frame_alloc));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal int StreamIndex { get; }
    internal TimeSpan? Duration { get; }
    internal bool Ended { get; private set; }
    internal long StartSample { get; private set; }
    internal int ResampleRate { get; private set; } = Rate;

    private void OpenInput(string fullPath)
    {
        AVDictionary* options = null;
        try
        {
            Check(ffmpeg.av_dict_set(&options, "protocol_whitelist", "file", 0), nameof(ffmpeg.av_dict_set));
            AVFormatContext* format = null;
            Check(ffmpeg.avformat_open_input(&format, fullPath, null, &options), nameof(ffmpeg.avformat_open_input));
            _format = format;
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    internal void SetInitialRate(int rate)
    {
        if (_resampler != null)
        {
            return;
        }

        ResampleRate = rate;
        _pcmStart = ToDeviceFrames(Math.Max(0, _streamStart - StartSample));
    }

    internal void Seek(TimeSpan position, int rate)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        _offset = _available = _invalidAttempts = 0;
        _draining = _decoderEnded = false;
        FreeResampler();
        StartSample = ffmpeg.av_rescale_q(Math.Max(0, position.Ticks), TickBase, SampleBase);
        SetInitialRate(rate);
        Ended = position >= Duration;
        if (!Ended)
        {
            var timestamp = ffmpeg.av_rescale_q
                (checked(Math.Max(_streamStart, StartSample) + _origin), SampleBase, _timeBase);
            Check
            (
                ffmpeg.av_seek_frame(_format, StreamIndex, timestamp, ffmpeg.AVSEEK_FLAG_BACKWARD),
                nameof(ffmpeg.av_seek_frame)
            );
            ffmpeg.avcodec_flush_buffers(_codec);
        }
    }

    // firstFrame 和返回值按双声道帧计数，destination 按交错采样值计数。
    internal int Read(Span<short> destination, long firstFrame, ref int budget)
    {
        ObjectDisposedException.ThrowIf(_format == null, this);
        var written = 0;
        var capacity = destination.Length / 2;
        while (written < capacity && !Ended && budget > 0)
        {
            if (_available == 0)
            {
                budget--;
                DecodeStep();
                continue;
            }

            var delta = _pcmStart - (firstFrame + written);
            var remaining = capacity - written;
            if (delta > 0)
            {
                var silence = (int)Math.Min(delta, remaining);
                destination.Slice(written * 2, silence * 2).Clear();
                written += silence;
                continue;
            }

            var skip = (int)Math.Min(-delta, _available);
            var count = Math.Min(remaining, _available - skip);
            _pcm.AsSpan((_offset + skip) * 2, count * 2).CopyTo(destination[(written * 2)..]);
            written += count;
            _offset += skip + count;
            _pcmStart += skip + count;
            _available -= skip + count;
        }

        return written;
    }

    private void DecodeStep()
    {
        if (!_decoderEnded)
        {
            var result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) && !_draining)
            {
                ReadPacket();
                return;
            }

            if (result != ffmpeg.AVERROR_EOF)
            {
                if (!SkipInvalid(result, nameof(ffmpeg.avcodec_receive_frame)))
                {
                    try
                    {
                        ConvertFrame(_frame);
                    }
                    finally
                    {
                        ffmpeg.av_frame_unref(_frame);
                    }
                }

                return;
            }

            _decoderEnded = true;
        }

        if (_resampler != null)
        {
            ConvertFrame(null);
        }

        Ended = _available == 0;
    }

    private void ReadPacket()
    {
        var result = ffmpeg.av_read_frame(_format, _packet);
        if (result == ffmpeg.AVERROR_EOF)
        {
            Check(ffmpeg.avcodec_send_packet(_codec, null), nameof(ffmpeg.avcodec_send_packet));
            _draining = true;
            return;
        }

        if (SkipInvalid(result, nameof(ffmpeg.av_read_frame)))
        {
            return;
        }

        try
        {
            if (_packet->stream_index == StreamIndex)
            {
                SkipInvalid(ffmpeg.avcodec_send_packet(_codec, _packet), nameof(ffmpeg.avcodec_send_packet));
            }
        }
        finally
        {
            ffmpeg.av_packet_unref(_packet);
        }
    }

    private void EnsureResampler(AVFrame* frame)
    {
        fixed (AVChannelLayout* layout = &_layout)
        {
            if (_resampler != null && _inputRate == frame->sample_rate && _inputFormat == frame->format &&
                ffmpeg.av_channel_layout_compare(layout, &frame->ch_layout) == 0)
            {
                return;
            }

            FreeResampler();
            Check(ffmpeg.av_channel_layout_copy(layout, &frame->ch_layout), nameof(ffmpeg.av_channel_layout_copy));
            _inputRate = frame->sample_rate;
            _inputFormat = frame->format;
        }

        var stereo = new AVChannelLayout();
        ffmpeg.av_channel_layout_default(&stereo, 2);
        try
        {
            SwrContext* context = null;
            var result = ffmpeg.swr_alloc_set_opts2
            (
                &context, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16, ResampleRate,
                &frame->ch_layout, (AVSampleFormat)frame->format, frame->sample_rate, 0, null
            );
            _resampler = context;
            Check(result, nameof(ffmpeg.swr_alloc_set_opts2));
            Check(ffmpeg.swr_init(_resampler), nameof(ffmpeg.swr_init));
        }
        finally
        {
            ffmpeg.av_channel_layout_uninit(&stereo);
        }
    }

    private void ConvertFrame(AVFrame* frame)
    {
        if (frame != null)
        {
            EnsureResampler(frame);
            if (frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE)
            {
                var start = ToDeviceFrames(ToSamples(frame->best_effort_timestamp) - _origin - StartSample)
                            - ffmpeg.swr_get_delay(_resampler, ResampleRate);
                // 忽略毫秒时间基的量化误差，避免在连续帧之间反复补零或裁剪。
                if (Math.Abs(start - _pcmStart) > ResampleRate / 1000)
                {
                    _pcmStart = start;
                }
            }
        }

        var input = frame == null ? 0 : frame->nb_samples;
        var capacity = ffmpeg.swr_get_out_samples(_resampler, input);
        Check(capacity, nameof(ffmpeg.swr_get_out_samples));
        if (_pcm.Length / 2 < capacity)
        {
            _pcm = new short[checked(capacity * 2)];
        }

        fixed (short* samples = _pcm)
        {
            var output = (byte*)samples;
            var count = ffmpeg.swr_convert
                (_resampler, &output, capacity, frame == null ? null : frame->extended_data, input);
            Check(count, nameof(ffmpeg.swr_convert));
            _offset = 0;
            _available = count;
        }
    }

    private long ToSamples(long timestamp) => ffmpeg.av_rescale_q(timestamp, _timeBase, SampleBase);
    private long ToDeviceFrames(long mediaSamples) => ffmpeg.av_rescale(mediaSamples, ResampleRate, Rate);

    private bool SkipInvalid(int result, string operation)
    {
        if (result == ffmpeg.AVERROR_INVALIDDATA)
        {
            // 读到新包即有进展；重复读包或取帧失败则不能无限跨 Pump 重试。
            if (++_invalidAttempts >= 128)
            {
                Check(result, operation);
            }

            if (_invalidAttempts == 1)
            {
                Trace.WriteLine($"[AudioOutput][SkipInvalid] Operation={operation} Code={result} Path={_path}");
            }

            return true;
        }

        Check(result, operation);
        _invalidAttempts = 0;
        return false;
    }

    private void RequirePointer(void* pointer, string operation)
    {
        if (pointer == null)
        {
            throw new InvalidOperationException($"{operation}: NULL Path={_path}");
        }
    }

    private void Check(int result, string operation)
    {
        if (result < 0)
        {
            throw new ExternalException($"{operation}: Code={result} Path={_path} Stream={StreamIndex}", result);
        }
    }

    private void FreeResampler()
    {
        if (_layout.nb_channels != 0)
        {
            fixed (AVChannelLayout* layout = &_layout)
            {
                ffmpeg.av_channel_layout_uninit(layout);
            }
        }

        if (_resampler != null)
        {
            fixed (SwrContext** context = &_resampler)
            {
                ffmpeg.swr_free(context);
            }
        }
    }

    /// <summary>在解码线程释放重采样器、解码器及独立输入。</summary>
    public void Dispose()
    {
        FreeResampler();
        if (_frame != null)
        {
            fixed (AVFrame** frame = &_frame)
            {
                ffmpeg.av_frame_free(frame);
            }
        }

        if (_packet != null)
        {
            fixed (AVPacket** packet = &_packet)
            {
                ffmpeg.av_packet_free(packet);
            }
        }

        if (_codec != null)
        {
            fixed (AVCodecContext** codec = &_codec)
            {
                ffmpeg.avcodec_free_context(codec);
            }
        }

        if (_format != null)
        {
            fixed (AVFormatContext** format = &_format)
            {
                ffmpeg.avformat_close_input(format);
            }
        }
    }
}
