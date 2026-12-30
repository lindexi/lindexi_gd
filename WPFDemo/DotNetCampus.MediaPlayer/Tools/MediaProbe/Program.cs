using System.Globalization;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace DotNetCampus.MediaPlayer.Tools.MediaProbe;

internal static unsafe class Program
{
    private enum ExitCode { Success, InvalidInput, NativeLoad, Demux, NoMediaStream, Decode }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]))
        {
            Console.Error.WriteLine("[MediaProbe][Usage] MediaProbe <LocalFilePath>");
            return (int)ExitCode.InvalidInput;
        }

        try
        {
            string path = Path.GetFullPath(args[0]);
            Console.WriteLine($"[MediaProbe][Input] Path={path}");
            if (!File.Exists(path))
            {
                Console.Error.WriteLine("[MediaProbe][InputFailed] Reason=FileNotFoundOrInaccessible");
                return (int)ExitCode.InvalidInput;
            }

            ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
            return (int)Probe(path);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[MediaProbe][InputFailed] Error={error.Message}");
            return (int)ExitCode.InvalidInput;
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                                     or NotSupportedException or TypeInitializationException or FileLoadException)
        {
            Console.Error.WriteLine($"[FFmpeg][LoadFailed] Error={error.GetBaseException().Message}");
            return (int)ExitCode.NativeLoad;
        }
    }

    private static ExitCode Probe(string path)
    {
        AVFormatContext* input = null;
        try
        {
            int result = ffmpeg.avformat_open_input(&input, path, null, null);
            if (result < 0)
                return Failed(nameof(ffmpeg.avformat_open_input), result, ExitCode.Demux);

            result = ffmpeg.avformat_find_stream_info(input, null);
            if (result < 0)
                return Failed(nameof(ffmpeg.avformat_find_stream_info), result, ExitCode.Demux);

            string duration = input->duration == ffmpeg.AV_NOPTS_VALUE ? "Unknown"
                : (input->duration / (double)ffmpeg.AV_TIME_BASE).ToString("0.######");
            Console.WriteLine($"[MediaProbe][Container] Format={Text(input->iformat->name)} DurationSeconds={duration} StreamCount={input->nb_streams}");
            for (uint i = 0; i < input->nb_streams; i++)
                PrintStream(input->streams[i]);

            int index = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (index == ffmpeg.AVERROR_STREAM_NOT_FOUND ||
                (index >= 0 && (input->streams[index]->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) != 0))
            {
                int audio = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
                if (audio >= 0 || index < 0)
                    index = audio;
            }

            return index < 0 ? Failed(nameof(ffmpeg.av_find_best_stream), index, ExitCode.NoMediaStream)
                : DecodeFirstFrame(input, input->streams[index]);
        }
        finally
        {
            if (input != null)
                ffmpeg.avformat_close_input(&input);
        }
    }

    private static void PrintStream(AVStream* stream)
    {
        AVCodecParameters* codec = stream->codecpar;
        AVDictionaryEntry* language = ffmpeg.av_dict_get(stream->metadata, "language", null, 0);
        Console.Write($"[MediaProbe][Stream] Index={stream->index} Type={ffmpeg.av_get_media_type_string(codec->codec_type)} Codec={ffmpeg.avcodec_get_name(codec->codec_id)} Language={(language == null ? "Unknown" : Text(language->value))} BitRate={codec->bit_rate}");
        switch (codec->codec_type)
        {
            case AVMediaType.AVMEDIA_TYPE_VIDEO:
                AVRational rate = stream->avg_frame_rate;
                if (rate.num <= 0 || rate.den <= 0)
                    rate = stream->r_frame_rate;
                string fps = rate.num > 0 && rate.den > 0 ? ((double)rate.num / rate.den).ToString("0.###") : "Unknown";
                Console.Write($" Width={codec->width} Height={codec->height} PixelFormat={ffmpeg.av_get_pix_fmt_name((AVPixelFormat)codec->format) ?? "Unknown"} FrameRate={rate.num}/{rate.den} Fps={fps}");
                break;
            case AVMediaType.AVMEDIA_TYPE_AUDIO:
                Console.Write($" SampleRate={codec->sample_rate} Channels={codec->ch_layout.nb_channels} SampleFormat={ffmpeg.av_get_sample_fmt_name((AVSampleFormat)codec->format) ?? "Unknown"}");
                break;
        }
        Console.WriteLine();
    }

    private static ExitCode DecodeFirstFrame(AVFormatContext* input, AVStream* stream)
    {
        Console.WriteLine($"[MediaProbe][DecodeFirstFrame] Index={stream->index} Type={ffmpeg.av_get_media_type_string(stream->codecpar->codec_type)}");
        AVCodec* decoder = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
        if (decoder == null)
            return Failed(nameof(ffmpeg.avcodec_find_decoder), ffmpeg.AVERROR_DECODER_NOT_FOUND);

        AVCodecContext* context = ffmpeg.avcodec_alloc_context3(decoder);
        AVPacket* packet = null;
        AVFrame* frame = null;
        try
        {
            if (context == null)
                return Failed(nameof(ffmpeg.avcodec_alloc_context3), ffmpeg.AVERROR(ffmpeg.ENOMEM));
            int result = ffmpeg.avcodec_parameters_to_context(context, stream->codecpar);
            if (result < 0)
                return Failed(nameof(ffmpeg.avcodec_parameters_to_context), result);
            result = ffmpeg.avcodec_open2(context, decoder, null);
            if (result < 0)
                return Failed(nameof(ffmpeg.avcodec_open2), result);

            packet = ffmpeg.av_packet_alloc();
            if (packet == null)
                return Failed(nameof(ffmpeg.av_packet_alloc), ffmpeg.AVERROR(ffmpeg.ENOMEM));
            frame = ffmpeg.av_frame_alloc();
            if (frame == null)
                return Failed(nameof(ffmpeg.av_frame_alloc), ffmpeg.AVERROR(ffmpeg.ENOMEM));

            while (true)
            {
                result = ffmpeg.av_read_frame(input, packet);
                bool flush = result == ffmpeg.AVERROR_EOF;
                if (result < 0 && !flush)
                    return Failed(nameof(ffmpeg.av_read_frame), result);
                if (!flush && packet->stream_index != stream->index)
                {
                    ffmpeg.av_packet_unref(packet);
                    continue;
                }

                result = ffmpeg.avcodec_send_packet(context, flush ? null : packet);
                ffmpeg.av_packet_unref(packet);
                if (result < 0)
                    return Failed(nameof(ffmpeg.avcodec_send_packet), result);
                result = ffmpeg.avcodec_receive_frame(context, frame);
                if (!flush && result == ffmpeg.AVERROR(ffmpeg.EAGAIN))
                    continue;
                if (result < 0)
                    return Failed(nameof(ffmpeg.avcodec_receive_frame), result);

                bool corrupt = frame->decode_error_flags != 0 || (frame->flags & ffmpeg.AV_FRAME_FLAG_CORRUPT) != 0;
                Console.Write($"[MediaProbe][FirstFrame] Call=avcodec_receive_frame Code={result} Index={stream->index} Pts={frame->pts} Corrupt={corrupt} DecodeErrorFlags={frame->decode_error_flags}");
                if (context->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                    Console.WriteLine($" Width={frame->width} Height={frame->height} PixelFormat={ffmpeg.av_get_pix_fmt_name((AVPixelFormat)frame->format)}");
                else
                    Console.WriteLine($" SampleRate={frame->sample_rate} Channels={frame->ch_layout.nb_channels} Samples={frame->nb_samples} SampleFormat={ffmpeg.av_get_sample_fmt_name((AVSampleFormat)frame->format)}");
                return corrupt ? ExitCode.Decode : ExitCode.Success;
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avcodec_free_context(&context);
        }
    }

    private static ExitCode Failed(string call, int code, ExitCode exitCode = ExitCode.Decode)
    {
        byte* buffer = stackalloc byte[256];
        string message = ffmpeg.av_strerror(code, buffer, 256) < 0 ? "Unknown" : Text(buffer);
        Console.Error.WriteLine($"[FFmpeg][Failed] Call={call} Code={code} Message={message} ExitCode={(int)exitCode}");
        return exitCode;
    }

    private static string Text(byte* value) => Marshal.PtrToStringUTF8((nint)value) ?? "Unknown";
}
