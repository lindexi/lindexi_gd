using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FFmpeg.AutoGen;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg.Tests;

[TestClass, DoNotParallelize]
public class FrameComparisonTests
{
    private static string Root([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../.."));

    /// <summary>对照清单中的 FLV1 和 GIF 样本，参考帧仅在内存中使用。</summary>
    [TestMethod]
    [DataRow("8.flv")]
    [DataRow("12.swf")]
    [DataRow("9.gif")]
    public void CompareCapturedFrames(string name)
    {
        var path = Path.Combine(Root(), "Assets/Video/Video1", name);
        var directory = Path.Combine(Root(), "artifacts/compatibility/frames");
        try
        {
            ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            var first = new Capture(Path.Combine(directory, name + ".First.png"));
            var middle = new Capture(Path.Combine(directory, name + ".Middle.png"));
            var count = Decode(path, first, middle);
            Assert.IsTrue(count > 0, path);
            File.WriteAllText(Path.Combine(Root(), "artifacts/compatibility", name + ".comparison.txt"),
                $"[FrameComparison][Compare] {name} Frames={count}\nFirst {first.Result}\nMiddle {middle.Result}\n");
        }
        catch (Exception error)
        {
            Trace.TraceError($"[FrameComparison][Compare] {path} | {directory} | {error}");
            throw;
        }
    }

    private sealed class Capture
    {
        private readonly BitmapSource _image;
        private readonly byte[] _pixels;
        private long _best = long.MaxValue;
        internal string Result { get; private set; } = string.Empty;

        internal Capture(string path)
        {
            using var file = File.OpenRead(path);
            var png = BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            _image = new FormatConvertedBitmap(png, PixelFormats.Bgra32, null, 0);
            _pixels = new byte[checked(_image.PixelWidth * _image.PixelHeight * 4)];
            _image.CopyPixels(_pixels, _image.PixelWidth * 4, 0);
        }

        internal unsafe void Compare(AVFrame* frame, int index)
        {
            Assert.AreEqual(_image.PixelWidth, frame->width);
            Assert.AreEqual(_image.PixelHeight, frame->height);
            long sum = 0, swapped = 0, flipped = 0;
            var large = 0;
            for (var y = 0; y < frame->height; y++)
            {
                var row = frame->data[0] + y * frame->linesize[0];
                var reverse = frame->data[0] + (frame->height - 1 - y) * frame->linesize[0];
                for (var x = 0; x < frame->width; x++)
                {
                    var offset = (y * frame->width + x) * 4;
                    var peak = 0;
                    for (var c = 0; c < 3; c++)
                    {
                        var value = _pixels[offset + c];
                        var diff = Math.Abs(value - row[x * 4 + c]);
                        peak = Math.Max(peak, diff);
                        sum += diff;
                        swapped += Math.Abs(value - row[x * 4 + 2 - c]);
                        flipped += Math.Abs(value - reverse[x * 4 + c]);
                    }
                    if (peak > 32) large++;
                }
            }
            if (sum >= _best) return;
            _best = sum;
            var pixels = frame->width * frame->height;
            var channels = pixels * 3.0;
            Result = $"Index={index} MAE={sum / channels:F3} SwapRB={swapped / channels:F3} FlipY={flipped / channels:F3} PeakOver32={large}/{pixels} Pts={frame->pts}";
        }
    }

    private static unsafe int Decode(string path, params Capture[] captures)
    {
        AVFormatContext* format = null;
        AVCodecContext* decoder = null;
        SwsContext* scaler = null;
        var packet = ffmpeg.av_packet_alloc();
        var frame = ffmpeg.av_frame_alloc();
        var bgra = ffmpeg.av_frame_alloc();
        try
        {
            if (packet == null || frame == null || bgra == null) throw new OutOfMemoryException();
            Check(ffmpeg.avformat_open_input(&format, path, null, null));
            Check(ffmpeg.avformat_find_stream_info(format, null));
            AVCodec* codec = null;
            var video = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &codec, 0);
            Check(video);
            decoder = ffmpeg.avcodec_alloc_context3(codec);
            if (decoder == null) throw new OutOfMemoryException();
            Check(ffmpeg.avcodec_parameters_to_context(decoder, format->streams[video]->codecpar));
            Check(ffmpeg.avcodec_open2(decoder, codec, null));
            var count = 0;
            while (true)
            {
                var read = ffmpeg.av_read_frame(format, packet);
                var eof = read == ffmpeg.AVERROR_EOF;
                if (!eof) Check(read);
                if (eof || packet->stream_index == video)
                {
                    Check(ffmpeg.avcodec_send_packet(decoder, eof ? null : packet));
                    while (true)
                    {
                        var result = ffmpeg.avcodec_receive_frame(decoder, frame);
                        if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF) break;
                        Check(result);
                        if (scaler == null)
                        {
                            bgra->width = frame->width;
                            bgra->height = frame->height;
                            bgra->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
                            Check(ffmpeg.av_frame_get_buffer(bgra, 0));
                            scaler = ffmpeg.sws_getContext(frame->width, frame->height, (AVPixelFormat)frame->format,
                                bgra->width, bgra->height, AVPixelFormat.AV_PIX_FMT_BGRA, ffmpeg.SWS_BILINEAR, null, null, null);
                            if (scaler == null) throw new InvalidOperationException(nameof(ffmpeg.sws_getContext));
                        }
                        Check(ffmpeg.sws_scale_frame(scaler, bgra, frame));
                        bgra->pts = frame->pts;
                        foreach (var capture in captures) capture.Compare(bgra, count);
                        count++;
                    }
                }
                ffmpeg.av_packet_unref(packet);
                if (eof) return count;
            }
        }
        finally
        {
            ffmpeg.sws_freeContext(scaler);
            ffmpeg.av_frame_free(&bgra);
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avcodec_free_context(&decoder);
            ffmpeg.avformat_close_input(&format);
        }
    }

    private static unsafe void Check(int result, [CallerArgumentExpression(nameof(result))] string? operation = null)
    {
        if (result >= 0) return;
        byte* buffer = stackalloc byte[1024];
        ffmpeg.av_strerror(result, buffer, 1024);
        throw new InvalidDataException($"{operation}: {result} | {Marshal.PtrToStringUTF8((nint)buffer)}");
    }
}
