using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

/// <summary>
/// 由同一个后台线程创建、读取、定位和释放。Pixels 由解码器复用，跨线程传递前需复制。
/// </summary>
internal sealed unsafe class VideoDecoder : IDisposable
{
    private static readonly AVRational TickBase = new AVRational { num = 1, den = (int)TimeSpan.TicksPerSecond };
    private static readonly AVRational ContainerBase = new AVRational { num = 1, den = ffmpeg.AV_TIME_BASE };

    // FFmpeg 只保存函数指针，回调还可能从解码线程池进入。
    private static readonly AVCodecContext_get_format SelectFormat = SelectD3D11Format;
    private readonly AVCodec* _decoder;
    private AVFrame* _download;
    private readonly long _startTicks;
    private readonly string _path;
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private AVFrame* _bgra;
    private SwsContext* _scaler;
    private readonly int _streamIndex;
    private readonly AVRational _timeBase;
    private readonly long _originTicks;
    private readonly long _frameTicks;
    private long _nextTicks;
    private long? _seekTicks;
    private bool _estimatedPosition;
    private bool _draining;
    private bool _ended;

    internal VideoDecoder(string path)
    {
        _path = path;
        try
        {
            OpenInput(Path.GetFullPath(path));
            Check(ffmpeg.avformat_find_stream_info(_format, null), nameof(ffmpeg.avformat_find_stream_info));

            AVCodec* decoder = null;
            _streamIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0);
            Check(_streamIndex, nameof(ffmpeg.av_find_best_stream));
            var stream = _format->streams[_streamIndex];
            _timeBase = stream->time_base;
            var streamStart = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : ToTicks(stream->start_time);
            _originTicks = _format->start_time != ffmpeg.AV_NOPTS_VALUE
                ? ffmpeg.av_rescale_q(_format->start_time, ContainerBase, TickBase)
                : streamStart;
            _startTicks = stream->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : streamStart - _originTicks;
            _nextTicks = _startTicks;
            if (_format->duration > 0)
            {
                Duration = TimeSpan.FromTicks(ffmpeg.av_rescale_q(_format->duration, ContainerBase, TickBase));
            }
            else if (stream->duration > 0)
            {
                Duration = TimeSpan.FromTicks(_nextTicks + ToTicks(stream->duration));
            }

            var rate = ffmpeg.av_guess_frame_rate(_format, stream, null);
            if (rate.num > 0 && rate.den > 0)
            {
                _frameTicks = ffmpeg.av_rescale_q(1, new AVRational { num = rate.den, den = rate.num }, TickBase);
            }

            _decoder = decoder;
            try
            {
                OpenCodec(SupportsD3D11());
            }
            catch (HardwareDecodeException error)
            {
                ReopenSoftware(error);
            }

            Width = _codec->width;
            Height = _codec->height;
            _packet = ffmpeg.av_packet_alloc();
            RequirePointer(_packet, nameof(ffmpeg.av_packet_alloc));
            _frame = ffmpeg.av_frame_alloc();
            RequirePointer(_frame, nameof(ffmpeg.av_frame_alloc));
            _bgra = ffmpeg.av_frame_alloc();
            RequirePointer(_bgra, nameof(ffmpeg.av_frame_alloc));
            Trace.WriteLine
                ($"[VideoDecoder][Open] Path={_path} Stream={_streamIndex} Size={Width}x{Height} Duration={Duration}");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal TimeSpan? Duration { get; }
    internal TimeSpan Position { get; private set; }
    internal int Width { get; private set; }
    internal int Height { get; private set; }
    internal byte[] Pixels { get; private set; } = Array.Empty<byte>();

    /// <summary>仅在实际输出 D3D11VA 解码帧后为真，切换软解或释放后为假。</summary>
    internal bool IsHardwareDecoding { get; private set; }

    private bool SupportsD3D11()
    {
        // libavcodec/codec.h 的匿名枚举 AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX 未由 AutoGen 7.1.1 导出。
        const int hardwareDeviceContext = 1 << 0;
        for (var index = 0;; index++)
        {
            var config = ffmpeg.avcodec_get_hw_config(_decoder, index);
            if (config == null)
            {
                return false;
            }

            if (config->device_type == AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA &&
                config->pix_fmt == AVPixelFormat.AV_PIX_FMT_D3D11 &&
                (config->methods & hardwareDeviceContext) != 0)
            {
                return true;
            }
        }
    }

    private static AVPixelFormat SelectD3D11Format(AVCodecContext* context, AVPixelFormat* formats)
    {
        for (; *formats != AVPixelFormat.AV_PIX_FMT_NONE; formats++)
        {
            if (*formats == AVPixelFormat.AV_PIX_FMT_D3D11)
            {
                return *formats;
            }
        }

        return AVPixelFormat.AV_PIX_FMT_NONE;
    }

    private void OpenCodec(bool hardware)
    {
        _codec = ffmpeg.avcodec_alloc_context3(_decoder);
        RequirePointer(_codec, nameof(ffmpeg.avcodec_alloc_context3));
        Check
        (
            ffmpeg.avcodec_parameters_to_context(_codec, _format->streams[_streamIndex]->codecpar),
            nameof(ffmpeg.avcodec_parameters_to_context)
        );
        _codec->pkt_timebase = _timeBase;
        if (hardware)
        {
            _download = ffmpeg.av_frame_alloc();
            RequirePointer(_download, nameof(ffmpeg.av_frame_alloc));
            // 直接交给 AVCodecContext 持有，关闭解码器时一并释放设备引用。
            Check
            (
                ffmpeg.av_hwdevice_ctx_create
                (
                    &_codec->hw_device_ctx, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
                    null, null, 0
                ), nameof(ffmpeg.av_hwdevice_ctx_create)
            );
            _codec->get_format = SelectFormat;
        }

        Check(ffmpeg.avcodec_open2(_codec, _decoder, null), nameof(ffmpeg.avcodec_open2));
    }

    private void ReopenSoftware(Exception error)
    {
        Trace.WriteLine
        (
            $"[VideoDecoder][FallbackToSoftware] Path={_path} Position={Position} SeekTicks={_seekTicks} Error={error}"
        );
        CloseCodec();
        OpenCodec(false);
    }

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

    internal void Seek(TimeSpan position)
    {
        ThrowIfDisposed();
        Trace.WriteLine($"[VideoDecoder][Seek] Path={_path} Position={position}");
        if (Duration.HasValue && position >= Duration.Value)
        {
            _ended = true;
            return;
        }

        var target = Math.Max(0, position.Ticks);
        var timestamp = ffmpeg.av_rescale_q(checked(target + _originTicks), TickBase, _timeBase);
        Check
        (
            ffmpeg.av_seek_frame(_format, _streamIndex, timestamp, ffmpeg.AVSEEK_FLAG_BACKWARD),
            nameof(ffmpeg.av_seek_frame)
        );
        ffmpeg.avcodec_flush_buffers(_codec);
        _draining = false;
        _ended = false;
        _seekTicks = target;
        _nextTicks = ffmpeg.AV_NOPTS_VALUE;
    }

    internal bool ReadFrame()
    {
        ThrowIfDisposed();
        try
        {
            return ReadFrameCore();
        }
        catch (HardwareDecodeException error)
        {
            var resume = _seekTicks ?? (IsHardwareDecoding ? Position.Ticks + 1 : (long?)null);
            ReopenSoftware(error);
            ResumeSoftware(resume);

            return ReadFrameCore();
        }
    }

    private void ResumeSoftware(long? resume)
    {
        if (resume.HasValue && (!_estimatedPosition || _seekTicks.HasValue))
        {
            try
            {
                Seek(TimeSpan.FromTicks(resume.Value));
                return;
            }
            catch (ExternalException error)
            {
                Trace.WriteLine($"[VideoDecoder][ReplayFromStart] Path={_path} SeekTicks={resume} Error={error}");
            }
        }

        // 首帧失败或无法定位时，从文件开头恢复，保留无时间戳裸流的推算起点。
        CloseInput();
        OpenInput(Path.GetFullPath(_path));
        Check(ffmpeg.avformat_find_stream_info(_format, null), nameof(ffmpeg.avformat_find_stream_info));
        _nextTicks = _startTicks;
        _seekTicks = resume;
        _draining = false;
    }

    private bool ReadFrameCore()
    {
        while (!_ended)
        {
            // 先取尽已有输出，再送下一个包；文件结束只送一次空包，继续取延迟帧。
            var result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == ffmpeg.AVERROR_EOF)
            {
                _ended = true;
                break;
            }

            if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) && !_draining)
            {
                SendNextPacket();
                continue;
            }

            if (IsInvalidData(result, nameof(ffmpeg.avcodec_receive_frame)))
            {
                continue;
            }

            try
            {
                if (TryOutputFrame())
                {
                    return true;
                }
            }
            finally
            {
                if (_download != null)
                {
                    ffmpeg.av_frame_unref(_download);
                }

                ffmpeg.av_frame_unref(_frame);
            }
        }

        return false;
    }

    private void SendNextPacket()
    {
        long? invalidOffset = null;
        while (true)
        {
            var result = ffmpeg.av_read_frame(_format, _packet);
            if (result == ffmpeg.AVERROR_EOF)
            {
                Check(ffmpeg.avcodec_send_packet(_codec, null), nameof(ffmpeg.avcodec_send_packet));
                _draining = true;
                return;
            }

            if (IsInvalidData(result, nameof(ffmpeg.av_read_frame)))
            {
                var input = _format->pb;
                var offset = input == null ? -1 : input->pos - (input->buf_end - input->buf_ptr);
                if (invalidOffset == offset)
                {
                    Check(result, nameof(ffmpeg.av_read_frame));
                }

                invalidOffset = offset;
                continue;
            }

            invalidOffset = null;

            try
            {
                if (_packet->stream_index != _streamIndex)
                {
                    continue;
                }

                if ((_packet->flags & ffmpeg.AV_PKT_FLAG_CORRUPT) != 0)
                {
                    Trace.WriteLine
                        ($"[VideoDecoder][SkipPacket] Path={_path} Pts={_packet->pts} Flags={_packet->flags}");
                    continue;
                }

                IsInvalidData(ffmpeg.avcodec_send_packet(_codec, _packet), nameof(ffmpeg.avcodec_send_packet));
                return;
            }
            finally
            {
                ffmpeg.av_packet_unref(_packet);
            }
        }
    }

    private bool TryOutputFrame()
    {
        var pts = _frame->best_effort_timestamp;
        if (pts == ffmpeg.AV_NOPTS_VALUE)
        {
            pts = _frame->pts;
        }

        // Seek 后尚未取得时间锚点时，不能用目标时间冒充预滚帧的时间。
        if (pts == ffmpeg.AV_NOPTS_VALUE && _nextTicks == ffmpeg.AV_NOPTS_VALUE)
        {
            return false;
        }

        var ticks = pts == ffmpeg.AV_NOPTS_VALUE ? _nextTicks : ToTicks(pts) - _originTicks;
        _nextTicks = ticks + (_frame->duration > 0 ? ToTicks(_frame->duration) : _frameTicks);
        if ((_frame->flags & ffmpeg.AV_FRAME_FLAG_CORRUPT) != 0 || _frame->decode_error_flags != 0)
        {
            Trace.WriteLine
            (
                $"[VideoDecoder][SkipFrame] Path={_path} Pts={pts} Flags={_frame->flags} Errors={_frame->decode_error_flags}"
            );
            return false;
        }

        if (_seekTicks.HasValue && ticks < _seekTicks.Value)
        {
            return false;
        }

        var input = _frame;
        if (_download != null)
        {
            if (_frame->format != (int)AVPixelFormat.AV_PIX_FMT_D3D11 || _frame->hw_frames_ctx == null)
            {
                throw new HardwareDecodeException
                    ($"avcodec_receive_frame: Expected D3D11 Format={_frame->format} Path={_path}");
            }

            Check(ffmpeg.av_hwframe_transfer_data(_download, _frame, 0), nameof(ffmpeg.av_hwframe_transfer_data));
            input = _download;
        }

        var width = input->width;
        var height = input->height;
        _scaler = ffmpeg.sws_getCachedContext
        (
            _scaler, width, height, (AVPixelFormat)input->format,
            width, height, AVPixelFormat.AV_PIX_FMT_BGRA, ffmpeg.SWS_BILINEAR, null, null, null
        );
        RequirePointer(_scaler, nameof(ffmpeg.sws_getCachedContext));

        // swscale 使用原生对齐缓冲区，只把每行有效像素复制给调用方。
        if (_bgra->width != width || _bgra->height != height)
        {
            ffmpeg.av_frame_unref(_bgra);
            _bgra->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            _bgra->width = width;
            _bgra->height = height;
            Check(ffmpeg.av_frame_get_buffer(_bgra, 0), nameof(ffmpeg.av_frame_get_buffer));
        }

        if (IsInvalidData(ffmpeg.sws_scale_frame(_scaler, _bgra, input), nameof(ffmpeg.sws_scale_frame)))
        {
            return false;
        }

        var stride = checked(width * 4);
        var length = checked(stride * height);
        if (Pixels.Length != length)
        {
            Pixels = new byte[length];
        }

        fixed (byte* destination = Pixels)
        {
            var source = _bgra->data[0];
            var sourceStride = _bgra->linesize[0];
            for (var y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(source + y * sourceStride, destination + y * stride, stride, stride);
            }
        }

        Width = width;
        Height = height;
        _estimatedPosition = pts == ffmpeg.AV_NOPTS_VALUE;
        IsHardwareDecoding = _download != null;
        Position = TimeSpan.FromTicks(ticks);
        _seekTicks = null;
        return true;
    }

    private long ToTicks(long timestamp) => ffmpeg.av_rescale_q(timestamp, _timeBase, TickBase);

    private bool IsInvalidData(int result, string operation)
    {
        if (result == ffmpeg.AVERROR_INVALIDDATA && (_download == null || operation == nameof(ffmpeg.av_read_frame)))
        {
            Trace.WriteLine($"[VideoDecoder][SkipInvalidData] Path={_path} Operation={operation} Code={result}");
            return true;
        }

        Check(result, operation);
        return false;
    }

    private void Check(int result, string operation)
    {
        if (result < 0)
        {
            var message = $"{operation}: Code={result} Path={_path} Stream={_streamIndex} Position={Position}";
            if (_download != null && operation != nameof(ffmpeg.av_read_frame) &&
                operation != nameof(ffmpeg.av_seek_frame))
            {
                throw new HardwareDecodeException(message, result);
            }

            throw new ExternalException(message, result);
        }
    }

    private void RequirePointer(void* pointer, string operation)
    {
        if (pointer == null)
        {
            var message = $"{operation}: NULL Path={_path} Stream={_streamIndex}";
            if (operation == nameof(ffmpeg.sws_getCachedContext) && _download != null)
            {
                throw new HardwareDecodeException(message);
            }

            throw new InvalidOperationException(message);
        }
    }

    private sealed class HardwareDecodeException : ExternalException
    {
        internal HardwareDecodeException(string message) : base(message)
        {
        }

        internal HardwareDecodeException(string message, int code) : base(message, code)
        {
        }
    }

    private void ThrowIfDisposed()
    {
        if (_format == null)
        {
            throw new ObjectDisposedException(nameof(VideoDecoder));
        }
    }

    /// <summary>在解码线程释放所有原生资源。</summary>
    public void Dispose()
    {
        if (_scaler != null)
        {
            ffmpeg.sws_freeContext(_scaler);
            _scaler = null;
        }

        if (_bgra != null)
        {
            var bgra = _bgra;
            ffmpeg.av_frame_free(&bgra);
            _bgra = null;
        }

        if (_frame != null)
        {
            var frame = _frame;
            ffmpeg.av_frame_free(&frame);
            _frame = null;
        }

        if (_packet != null)
        {
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            _packet = null;
        }

        CloseCodec();
        CloseInput();
        Pixels = Array.Empty<byte>();
    }

    private void CloseCodec()
    {
        IsHardwareDecoding = false;
        if (_download != null)
        {
            var download = _download;
            ffmpeg.av_frame_free(&download);
            _download = null;
        }

        if (_codec != null)
        {
            var codec = _codec;
            ffmpeg.avcodec_free_context(&codec);
            _codec = null;
        }
    }

    private void CloseInput()
    {
        if (_format != null)
        {
            var format = _format;
            ffmpeg.avformat_close_input(&format);
            _format = null;
        }
    }
}
