using System.Diagnostics;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace FFmpeg.Core;

/// <summary>在调用方提供的 D3D11 设备上顺序解码本地文件的 H.264 视频。实例须在同一线程使用。</summary>
public sealed unsafe class D3D11VideoDecoder : IDisposable
{
    private readonly VideoDecoder _decoder;

    /// <summary>解码表面的可见尺寸、数组切片和相对播放时间。纹理借用至下一次读取或释放。</summary>
    public readonly record struct Frame(nint Texture, uint Slice, int Width, int Height, TimeSpan Position);

    /// <summary>打开本地 H.264 视频；device 必须是有效的 ID3D11Device，解码器持有独立引用。</summary>
    public D3D11VideoDecoder(string path, nint device, TimeSpan startPosition = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfZero(device);
        _decoder = new VideoDecoder(path, startPosition, () => device, requireHardware: true);
    }

    /// <summary>媒体总时长，未知为零。</summary>
    public TimeSpan Duration => _decoder.Duration;

    /// <summary>读取下一张 GPU 帧，读到视频末尾时返回 false。</summary>
    public bool TryReadFrame(out Frame frame) => _decoder.TryReadFrame(out frame);

    /// <summary>释放解码器、最后一帧、输入文件和 D3D11 设备引用。</summary>
    public void Dispose() => _decoder.Dispose();
}

internal sealed class HardwareVideoException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

internal sealed unsafe class VideoDecoder : IDisposable
{
    private static readonly AVCodecContext_get_format s_selectFormat = SelectFormat;
    private readonly bool _hardware;
    private SwsContext* _scaler;
    private AVFrame* _converted;
    private bool _hasFrame;
    private readonly LocalMediaInput _media;
    private AVFormatContext* _input => _media.Context;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private int _videoStream;
    private AVRational _timeBase;
    private double _frameInterval;
    private double _origin;
    private double _initialTimestamp;
    private bool _seeking;
    private TimeSpan _target;
    private double? _lastTimestamp;
    private bool _draining;

    internal VideoDecoder(string path, TimeSpan startPosition, Func<nint>? getDevice = null, bool requireHardware = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(startPosition, TimeSpan.Zero);
        _media = new LocalMediaInput(path);
        try
        {
            _videoStream = _media.FindVideo(out var decoder);
            if (_videoStream < 0)
            {
                Trace.TraceInformation("FFmpeg video.select: no-decodable-stream result={0}", _videoStream);
                if (requireHardware) throw new NotSupportedException("No decodable video stream was found.");
                return;
            }
            var stream = _input->streams[_videoStream];
            var parameters = stream->codecpar;
            Trace.TraceInformation("FFmpeg video.select: index={0} codec={1} decoder={2} size={3}x{4} pixelFormat={5} profile={6} level={7} timeBase={8}/{9} avgFps={10}/{11}",
                _videoStream, parameters->codec_id, Marshal.PtrToStringUTF8((nint)decoder->name), parameters->width, parameters->height,
                (AVPixelFormat)parameters->format, parameters->profile, parameters->level, stream->time_base.num, stream->time_base.den,
                stream->avg_frame_rate.num, stream->avg_frame_rate.den);
            bool eligible = parameters->codec_id == AVCodecID.AV_CODEC_ID_H264 &&
                parameters->format is (int)AVPixelFormat.AV_PIX_FMT_NONE or (int)AVPixelFormat.AV_PIX_FMT_YUV420P or
                    (int)AVPixelFormat.AV_PIX_FMT_YUVJ420P;
            nint device = eligible ? getDevice?.Invoke() ?? 0 : 0;
            _hardware = device != 0;
            Trace.TraceInformation("FFmpeg video.route: mode={0} reason={1}", _hardware ? "d3d11va" : "software",
                _hardware ? "eligible-device" : getDevice == null ? "hardware-not-requested" :
                !eligible ? "codec-or-pixel-format-ineligible" : "no-d3d11-device");
            if (requireHardware && !_hardware)
                throw new NotSupportedException("This video is not compatible with the H.264 D3D11VA path.");
            // Keep the existing single-thread policy for the pinned Win32 video decoder build.
            if (!_hardware)
            {
                _codec = _media.OpenSoftwareDecoder(ref _videoStream, ref decoder, singleThread: true);
                stream = _input->streams[_videoStream];
            }
            _timeBase = stream->time_base;
            if (_timeBase.num <= 0 || _timeBase.den <= 0) throw new InvalidDataException("Invalid video time base.");
            _origin = _input->start_time != ffmpeg.AV_NOPTS_VALUE ? _input->start_time / 1_000_000.0
                : stream->start_time != ffmpeg.AV_NOPTS_VALUE ? stream->start_time * ffmpeg.av_q2d(_timeBase) : 0;
            Duration = _media.GetDuration(stream);
            _target = startPosition;
            if (_target > TimeSpan.Zero)
            {
                if (stream->start_time == ffmpeg.AV_NOPTS_VALUE || _origin + _target.TotalSeconds > stream->start_time * ffmpeg.av_q2d(_timeBase))
                {
                    long target = checked((long)Math.Floor((_origin + _target.TotalSeconds) / ffmpeg.av_q2d(_timeBase)));
                    Check(_media.SeekFrame(_videoStream, target), nameof(ffmpeg.av_seek_frame));
                    _initialTimestamp = _target.TotalSeconds;
                    _seeking = true;
                }
            }
            var frameRate = ffmpeg.av_guess_frame_rate(_input, stream, null);
            _frameInterval = frameRate.num > 0 && frameRate.den > 0 ? (double)frameRate.den / frameRate.num : 1.0 / 30;

            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            if (_packet == null || _frame == null) throw new OutOfMemoryException();
            if (_hardware)
            {
                _codec = ffmpeg.avcodec_alloc_context3(decoder);
                if (_codec == null) throw new OutOfMemoryException();
                CheckDecode(ffmpeg.avcodec_parameters_to_context(_codec, stream->codecpar), nameof(ffmpeg.avcodec_parameters_to_context));
                _codec->pkt_timebase = _timeBase;
                _codec->thread_count = 1;
                _codec->get_format = s_selectFormat;
                _codec->hw_device_ctx = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
                if (_codec->hw_device_ctx == null)
                {
                    Trace.TraceWarning("FFmpeg video.av_hwdevice_ctx_alloc: mode=d3d11va result=null");
                    throw new HardwareVideoException("FFmpeg D3D11VA device context is unavailable.");
                }
                var hardware = (AVHWDeviceContext*)_codec->hw_device_ctx->data;
                var d3d = (AVD3D11VADeviceContext*)hardware->hwctx;
                Marshal.AddRef(device);
                d3d->device = (ID3D11Device*)device;
                CheckDecode(ffmpeg.av_hwdevice_ctx_init(_codec->hw_device_ctx), nameof(ffmpeg.av_hwdevice_ctx_init));
                CheckDecode(ffmpeg.avcodec_open2(_codec, decoder, null), nameof(ffmpeg.avcodec_open2));
            }
            Trace.TraceInformation("FFmpeg video.avcodec_open2: mode={0} fps={1}/{2}",
                _hardware ? "d3d11va" : "software", frameRate.num, frameRate.den);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, Dispose);
            if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
            throw;
        }
    }

    internal TimeSpan Duration { get; }
    internal bool HasVideo => _videoStream >= 0;
    internal bool IsHardware => _hardware;

    internal bool TryReadFrame(out D3D11VideoDecoder.Frame frame)
    {
        ObjectDisposedException.ThrowIf(_codec == null, this);
        while (true)
        {
            int result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == 0)
            {
                if (_hardware && (_frame->format != (int)AVPixelFormat.AV_PIX_FMT_D3D11 || _frame->data[0] == null))
                {
                    Trace.TraceWarning("FFmpeg video.avcodec_receive_frame: mode=d3d11va pixelFormat={0} hasTexture={1}",
                        (AVPixelFormat)_frame->format, _frame->data[0] != null);
                    throw new HardwareVideoException("The H.264 decoder did not return a D3D11VA texture.");
                }
                _hasFrame = true;
                long pts = _frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? _frame->best_effort_timestamp : _frame->pts;
                TimeSpan position = GetPosition(pts);
                if (position < _target) continue;
                _seeking = false;
                frame = new D3D11VideoDecoder.Frame(_hardware ? (nint)_frame->data[0] : 0,
                    _hardware ? (uint)(nuint)_frame->data[1] : 0,
                    _frame->width, _frame->height, position);
                return true;
            }
            if (result == ffmpeg.AVERROR_EOF)
            {
                if (!_hasFrame && _target == TimeSpan.Zero)
                {
                    Trace.TraceError("FFmpeg video.avcodec_receive_frame: result={0} reason=eof-before-first-frame", result);
                    if (_hardware) throw new HardwareVideoException("The H.264 decoder did not produce a D3D11VA frame.");
                    throw new InvalidDataException("FFmpeg did not decode a video frame.");
                }
                frame = default;
                return false;
            }
            if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _draining)
                CheckDecode(result, nameof(ffmpeg.avcodec_receive_frame));

            do
            {
                result = _media.ReadPacket(_packet);
                if (result < 0 || _packet->stream_index == _videoStream) break;
                ffmpeg.av_packet_unref(_packet);
            } while (true);

            if (result == ffmpeg.AVERROR_EOF)
            {
                _draining = true;
                CheckDecode(ffmpeg.avcodec_send_packet(_codec, null), "avcodec_send_packet (drain)");
                continue;
            }
            Check(result, nameof(ffmpeg.av_read_frame));
            result = ffmpeg.avcodec_send_packet(_codec, _packet);
            ffmpeg.av_packet_unref(_packet);
            CheckDecode(result, nameof(ffmpeg.avcodec_send_packet));
        }
    }

    internal (nint Pixels, int Stride, double PixelAspectRatio) ConvertSoftwareFrame()
    {
        ObjectDisposedException.ThrowIf(_codec == null, this);
        if (_hardware || _frame->data[0] == null)
            throw new InvalidOperationException("No software frame is available for conversion.");

        int width = _frame->width, height = _frame->height;
        const AVPixelFormat outputFormat = AVPixelFormat.AV_PIX_FMT_BGRA;
        var inputFormat = (AVPixelFormat)_frame->format;
        if (ffmpeg.sws_isSupportedInput(inputFormat) <= 0)
            throw new NotSupportedException($"Unsupported software pixel format: {inputFormat}.");
        Check(ffmpeg.av_image_check_size((uint)width, (uint)height, 0, null), nameof(ffmpeg.av_image_check_size));
        if (_converted == null)
        {
            _converted = ffmpeg.av_frame_alloc();
            if (_converted == null) throw new OutOfMemoryException();
        }
        if (_converted->data[0] == null || _converted->width != width || _converted->height != height)
        {
            ffmpeg.av_frame_unref(_converted);
            _converted->format = (int)outputFormat;
            _converted->width = width;
            _converted->height = height;
            Check(ffmpeg.av_frame_get_buffer(_converted, 0), nameof(ffmpeg.av_frame_get_buffer));
        }

        Check(ffmpeg.av_frame_make_writable(_converted), nameof(ffmpeg.av_frame_make_writable));
        _scaler = ffmpeg.sws_getCachedContext(_scaler, width, height, inputFormat,
            width, height, outputFormat, ffmpeg.SWS_BILINEAR, null, null, null);
        if (_scaler == null)
        {
            Trace.TraceError("FFmpeg video.sws_getCachedContext: result=null size={0}x{1} inputFormat={2} outputFormat={3}",
                width, height, (AVPixelFormat)_frame->format, outputFormat);
            throw new InvalidOperationException("FFmpeg could not create the software video converter.");
        }

        int colorSpace = _frame->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => ffmpeg.SWS_CS_ITU709,
            AVColorSpace.AVCOL_SPC_BT2020_NCL => ffmpeg.SWS_CS_BT2020,
            AVColorSpace.AVCOL_SPC_SMPTE240M => ffmpeg.SWS_CS_SMPTE240M,
            AVColorSpace.AVCOL_SPC_FCC => ffmpeg.SWS_CS_FCC,
            _ => ffmpeg.SWS_CS_DEFAULT
        };
        var coefficients = (int_array4*)ffmpeg.sws_getCoefficients(colorSpace);
        int fullRange = _frame->color_range == AVColorRange.AVCOL_RANGE_JPEG || inputFormat is
            AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P or AVPixelFormat.AV_PIX_FMT_YUVJ444P or
            AVPixelFormat.AV_PIX_FMT_YUVJ440P or AVPixelFormat.AV_PIX_FMT_YUVJ411P ? 1 : 0;
        Check(ffmpeg.sws_setColorspaceDetails(_scaler, in *coefficients, fullRange, in *coefficients, 1, 0, 1 << 16, 1 << 16),
            nameof(ffmpeg.sws_setColorspaceDetails));
        int rows = ffmpeg.sws_scale(_scaler, _frame->data, _frame->linesize, 0, height, _converted->data, _converted->linesize);
        Check(rows, nameof(ffmpeg.sws_scale));
        if (rows != height || _converted->linesize[0] < (long)width * 4)
            throw new InvalidDataException("FFmpeg did not convert a complete BGRA frame.");
        var aspect = ffmpeg.av_guess_sample_aspect_ratio(_input, _input->streams[_videoStream], _frame);
        double pixelAspectRatio = aspect.num > 0 && aspect.den > 0 ? ffmpeg.av_q2d(aspect) : 1;
        return ((nint)_converted->data[0], _converted->linesize[0], pixelAspectRatio);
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
        var converted = _converted;
        _converted = null;
        if (converted != null) ffmpeg.av_frame_free(&converted);
        if (_scaler != null) ffmpeg.sws_freeContext(_scaler);
        _scaler = null;
        var frame = _frame;
        var packet = _packet;
        var codec = _codec;
        _frame = null;
        _packet = null;
        _codec = null;
        if (frame != null) ffmpeg.av_frame_free(&frame);
        if (packet != null) ffmpeg.av_packet_free(&packet);
        if (codec != null) ffmpeg.avcodec_free_context(&codec);
    }

    private TimeSpan GetPosition(long pts)
    {
        double next = _lastTimestamp is { } last ? last + _frameInterval : _initialTimestamp;
        if (pts != ffmpeg.AV_NOPTS_VALUE)
        {
            double seconds = pts * ffmpeg.av_q2d(_timeBase) - _origin;
            if (Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds)
                next = Math.Max(_lastTimestamp ?? double.MinValue, seconds);
        }
        _lastTimestamp = next;
        if (!_seeking && next < 0) return TimeSpan.Zero;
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

    private void CheckDecode(int result, string operation)
    {
        if (_hardware && result < 0 && result != ffmpeg.AVERROR(ffmpeg.ENOMEM))
        {
            string context = GetError(result, operation);
            Trace.TraceWarning("FFmpeg video.decode: mode=d3d11va {0}", context);
            throw new HardwareVideoException($"D3D11VA {context}");
        }
        Check(result, operation);
    }

    private static void Check(int result, string operation)
    {
        if (result >= 0) return;
        if (result == ffmpeg.AVERROR(ffmpeg.ENOMEM))
        {
            Trace.TraceError("FFmpeg video.{0}: result={1}", operation, result);
            throw new OutOfMemoryException(operation);
        }
        string context = GetError(result, operation);
        Trace.TraceError("FFmpeg video.decode: {0}", context);
        throw new InvalidOperationException(context);
    }

    private static string GetError(int result, string operation)
    {
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        return $"{operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result})";
    }
}
