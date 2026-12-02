using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace FFmpeg.Core;

/// <summary>在调用方提供的 D3D11 设备上顺序解码本地 MP4 的 H.264 视频。实例须在同一线程使用。</summary>
public sealed unsafe class D3D11VideoDecoder : IDisposable
{
    private static readonly AVCodecContext_get_format s_selectFormat = SelectFormat;
    private AVFormatContext* _input;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private int _videoStream;
    private AVRational _timeBase;
    private double _frameInterval;
    private double _origin;
    private TimeSpan _target;
    private double? _lastTimestamp;
    private bool _draining;

    /// <summary>解码表面的可见尺寸、数组切片和相对播放时间。纹理借用至下一次读取或释放。</summary>
    public readonly record struct Frame(nint Texture, uint Slice, int Width, int Height, TimeSpan Position);

    /// <summary>打开本地 MP4；device 必须是有效的 ID3D11Device，解码器持有独立引用。</summary>
    public D3D11VideoDecoder(string path, nint device, TimeSpan startPosition = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfZero(device);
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
            AVCodec* decoder = null;
            _videoStream = ffmpeg.av_find_best_stream(_input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0);
            Check(_videoStream, nameof(ffmpeg.av_find_best_stream));
            var stream = _input->streams[_videoStream];
            if (stream->codecpar->codec_id != AVCodecID.AV_CODEC_ID_H264)
                throw new NotSupportedException("Only H.264 video is supported.");
            _timeBase = stream->time_base;
            _origin = _input->start_time != ffmpeg.AV_NOPTS_VALUE ? _input->start_time / 1_000_000.0
                : stream->start_time != ffmpeg.AV_NOPTS_VALUE ? stream->start_time * ffmpeg.av_q2d(_timeBase) : 0;
            Duration = _input->duration > 0 ? TimeSpan.FromMicroseconds(_input->duration) :
                stream->duration > 0 ? TimeSpan.FromSeconds(stream->duration * ffmpeg.av_q2d(_timeBase)) : TimeSpan.Zero;
            _target = startPosition;
            if (_target > TimeSpan.Zero)
            {
                long target = (long)Math.Floor((_origin + _target.TotalSeconds) / ffmpeg.av_q2d(_timeBase));
                Check(ffmpeg.av_seek_frame(_input, _videoStream, target, ffmpeg.AVSEEK_FLAG_BACKWARD), nameof(ffmpeg.av_seek_frame));
            }
            var frameRate = ffmpeg.av_guess_frame_rate(_input, stream, null);
            _frameInterval = frameRate.num > 0 && frameRate.den > 0 ? (double)frameRate.den / frameRate.num : 1.0 / 30;

            _codec = ffmpeg.avcodec_alloc_context3(decoder);
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            if (_codec == null || _packet == null || _frame == null) throw new OutOfMemoryException();
            Check(ffmpeg.avcodec_parameters_to_context(_codec, stream->codecpar), nameof(ffmpeg.avcodec_parameters_to_context));
            _codec->thread_count = 1;
            _codec->get_format = s_selectFormat;
            _codec->hw_device_ctx = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
            if (_codec->hw_device_ctx == null) throw new NotSupportedException("FFmpeg D3D11VA is unavailable.");
            var hardware = (AVHWDeviceContext*)_codec->hw_device_ctx->data;
            var d3d = (AVD3D11VADeviceContext*)hardware->hwctx;
            Marshal.AddRef(device);
            d3d->device = (ID3D11Device*)device;
            Check(ffmpeg.av_hwdevice_ctx_init(_codec->hw_device_ctx), nameof(ffmpeg.av_hwdevice_ctx_init));
            Check(ffmpeg.avcodec_open2(_codec, decoder, null), nameof(ffmpeg.avcodec_open2));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>媒体总时长，未知为零。</summary>
    public TimeSpan Duration { get; }

    /// <summary>读取下一张 GPU 帧，读到视频末尾时返回 false。</summary>
    public bool TryReadFrame(out Frame frame)
    {
        ObjectDisposedException.ThrowIf(_codec == null, this);
        ffmpeg.av_frame_unref(_frame);
        while (true)
        {
            int result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == 0)
            {
                if (_frame->format != (int)AVPixelFormat.AV_PIX_FMT_D3D11 || _frame->data[0] == null)
                    throw new InvalidOperationException("The H.264 decoder did not return a D3D11VA texture.");
                TimeSpan position = GetPosition(_frame->best_effort_timestamp);
                if (position < _target)
                {
                    ffmpeg.av_frame_unref(_frame);
                    continue;
                }
                frame = new Frame((nint)_frame->data[0], (uint)(nuint)_frame->data[1],
                    _frame->width, _frame->height, position);
                return true;
            }
            if (result == ffmpeg.AVERROR_EOF)
            {
                frame = default;
                return false;
            }
            if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _draining)
                Check(result, nameof(ffmpeg.avcodec_receive_frame));

            do
            {
                result = ffmpeg.av_read_frame(_input, _packet);
                if (result < 0 || _packet->stream_index == _videoStream) break;
                ffmpeg.av_packet_unref(_packet);
            } while (true);

            if (result == ffmpeg.AVERROR_EOF)
            {
                _draining = true;
                Check(ffmpeg.avcodec_send_packet(_codec, null), "avcodec_send_packet (drain)");
                continue;
            }
            Check(result, nameof(ffmpeg.av_read_frame));
            result = ffmpeg.avcodec_send_packet(_codec, _packet);
            ffmpeg.av_packet_unref(_packet);
            Check(result, nameof(ffmpeg.avcodec_send_packet));
        }
    }

    /// <summary>释放解码器、最后一帧、输入文件和 D3D11 设备引用。</summary>
    public void Dispose()
    {
        var frame = _frame;
        var packet = _packet;
        var codec = _codec;
        var input = _input;
        _frame = null;
        _packet = null;
        _codec = null;
        _input = null;
        if (frame != null) ffmpeg.av_frame_free(&frame);
        if (packet != null) ffmpeg.av_packet_free(&packet);
        if (codec != null) ffmpeg.avcodec_free_context(&codec);
        if (input != null) ffmpeg.avformat_close_input(&input);
    }

    private TimeSpan GetPosition(long pts)
    {
        double next = _lastTimestamp is { } last ? last + _frameInterval : _target.TotalSeconds;
        if (pts != ffmpeg.AV_NOPTS_VALUE)
        {
            double seconds = pts * ((double)_timeBase.num / _timeBase.den);
            next = Math.Max(_lastTimestamp ?? double.MinValue, seconds - _origin);
        }
        _lastTimestamp = next;
        return TimeSpan.FromSeconds(next);
    }

    private static AVPixelFormat SelectFormat(AVCodecContext* context, AVPixelFormat* format)
    {
        for (; *format != AVPixelFormat.AV_PIX_FMT_NONE; format++)
        {
            if (*format == AVPixelFormat.AV_PIX_FMT_D3D11) return *format;
        }
        return AVPixelFormat.AV_PIX_FMT_NONE;
    }

    private static void Check(int result, string operation)
    {
        if (result >= 0) return;
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        throw new InvalidOperationException($"{operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result})");
    }
}
