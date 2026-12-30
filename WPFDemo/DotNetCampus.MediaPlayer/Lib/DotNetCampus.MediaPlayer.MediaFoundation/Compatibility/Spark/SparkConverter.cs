using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

internal static class SparkConverter
{
    internal static void Convert(string source, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Trace.WriteLine($"[SparkConverter][Convert] Source={source} Target={target}");
        string audioPath = target + ".mp3";
        FileStream? audio = null;
        try
        {
            try
            {
                foreach (var packet in SparkContainer.Read(source))
                {
                    token.ThrowIfCancellationRequested();
                    if (!packet.IsAudio)
                    {
                        continue;
                    }

                    audio ??= new FileStream(audioPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    audio.Write(packet.Data);
                }
            }
            finally
            {
                audio?.Dispose();
            }

            try
            {
                WriteVideo(source, target, audio is null ? null : audioPath, token);
            }
            catch (COMException error) when (audio is not null && !token.IsCancellationRequested)
            {
                Trace.TraceWarning($"[SparkConverter][RetryVideoOnly] Source={source} {error}");
                WriteVideo(source, target, null, token);
            }
        }
        finally
        {
            if (audio is not null)
            {
                File.Delete(audioPath);
            }
        }
    }

    private static void WriteVideo(string source, string target, string? audioPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var decoder = new SparkDecoder();
        using var frames = DecodeFrames(source, decoder, token).GetEnumerator();
        if (!frames.MoveNext())
        {
            throw new InvalidDataException($"未找到可解码的 Spark 视频帧：{source}");
        }

        int width = decoder.Width, height = decoder.Height;
        using var writer = new CompatibilityVideoWriter(target, width, height, audioPath);
        TimeSpan previous = frames.Current;
        TimeSpan duration = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 30);
        // 解码器复用像素缓冲区，保留上一帧直到下一有效时间戳确定其时长。
        byte[] pending = (byte[])decoder.Pixels.Clone();
        while (frames.MoveNext())
        {
            if (decoder.Width != width || decoder.Height != height)
            {
                throw new InvalidDataException($"Spark 视频帧尺寸发生变化：{source}");
            }

            if (frames.Current > previous)
            {
                duration = frames.Current - previous;
                writer.WriteFrame(pending, duration);
                previous = frames.Current;
            }

            decoder.Pixels.CopyTo(pending, 0);
        }

        token.ThrowIfCancellationRequested();
        writer.WriteFrame(pending, duration);
        token.ThrowIfCancellationRequested();
        writer.Complete();
    }

    private static IEnumerable<TimeSpan> DecodeFrames(string source, SparkDecoder decoder, CancellationToken token)
    {
        foreach (var packet in SparkContainer.Read(source))
        {
            token.ThrowIfCancellationRequested();
            if (packet.IsAudio)
            {
                continue;
            }

            try
            {
                if (!decoder.Decode(packet.Data))
                {
                    continue;
                }
            }
            catch (InvalidDataException error)
            {
                Trace.TraceWarning
                    ($"[SparkConverter][SkipFrame] Source={source} Timestamp={packet.Timestamp} {error.Message}");
                continue;
            }

            token.ThrowIfCancellationRequested();
            yield return packet.Timestamp;
        }

        token.ThrowIfCancellationRequested();
    }
}
