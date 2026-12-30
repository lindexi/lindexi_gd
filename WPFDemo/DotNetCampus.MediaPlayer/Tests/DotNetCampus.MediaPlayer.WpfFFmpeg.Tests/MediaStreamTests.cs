using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.AutoGen;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg.Tests;

[TestClass, DoNotParallelize]
public class MediaStreamTests
{
    private static string Report([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../artifacts/compatibility/streams.txt"));

    /// <summary>每轮诊断重新生成清单。</summary>
    [ClassInitialize]
    public static void Initialize(TestContext context)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Report())!);
        File.WriteAllText(Report(), string.Empty);
    }

    /// <summary>只读记录样本的原始文件头、容器及所有媒体流。</summary>
    [TestMethod, DynamicData(nameof(VideoCompatibilityTests.Videos), typeof(VideoCompatibilityTests))]
    public void WhenProbingSampleThenRecordStreams(string path)
    {
        if (string.IsNullOrEmpty(path)) Assert.Inconclusive();

        var entry = new StringBuilder(path);
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[16];
            var count = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            entry.AppendLine($" | Bytes={file.Length} | Magic={Convert.ToHexString(header[..count])}");
            ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            Probe(path, entry);
        }
        catch (Exception error)
        {
            entry.AppendLine($"[MediaStream][Probe] {path} | {error}");
            Trace.TraceError($"[MediaStream][Probe] {path} | {error}");
            throw;
        }
        finally
        {
            File.AppendAllText(Report(), entry.ToString());
        }
    }

    private static unsafe void Probe(string path, StringBuilder entry)
    {
        AVFormatContext* format = null;
        try
        {
            Check(ffmpeg.avformat_open_input(&format, path, null, null), nameof(ffmpeg.avformat_open_input));
            entry.AppendLine($"Container={Marshal.PtrToStringUTF8((nint)format->iformat->name)}");
            Check(ffmpeg.avformat_find_stream_info(format, null), nameof(ffmpeg.avformat_find_stream_info));
            entry.AppendLine($"DurationUs={Duration(format->duration)} | BitRate={format->bit_rate} | Streams={format->nb_streams}");
            for (var i = 0; i < format->nb_streams; i++)
            {
                var stream = format->streams[i];
                var codec = stream->codecpar;
                entry.Append($"Stream={i} | Type={ffmpeg.av_get_media_type_string(codec->codec_type)} | Codec={ffmpeg.avcodec_get_name(codec->codec_id)} | BitRate={codec->bit_rate}");
                entry.Append($" | DurationTicks={Duration(stream->duration)} | TimeBase={stream->time_base.num}/{stream->time_base.den}");
                if (codec->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO)
                {
                    entry.Append($" | Size={codec->width}x{codec->height} | PixelFormat={ffmpeg.av_get_pix_fmt_name((AVPixelFormat)codec->format)} | AvgFrameRate={stream->avg_frame_rate.num}/{stream->avg_frame_rate.den}");
                }
                else if (codec->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                {
                    entry.Append($" | SampleRate={codec->sample_rate} | Channels={codec->ch_layout.nb_channels} | SampleFormat={ffmpeg.av_get_sample_fmt_name((AVSampleFormat)codec->format)}");
                }
                entry.AppendLine();
            }
        }
        finally
        {
            ffmpeg.avformat_close_input(&format);
        }
    }

    private static string Duration(long value) => value == ffmpeg.AV_NOPTS_VALUE ? "N/A" : value.ToString();

    private static unsafe void Check(int result, string operation)
    {
        if (result >= 0) return;
        byte* buffer = stackalloc byte[1024];
        ffmpeg.av_strerror(result, buffer, 1024);
        throw new InvalidDataException($"{operation}: {result} | {Marshal.PtrToStringUTF8((nint)buffer)}");
    }
}
