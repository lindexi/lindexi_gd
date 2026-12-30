using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

internal static class SparkContainer
{
    internal readonly record struct Packet(bool IsAudio, TimeSpan Timestamp, byte[] Data);

    internal static IEnumerable<Packet> Read(string path)
    {
        Trace.WriteLine($"[SparkContainer][Read] {path}");
        using var file = File.OpenRead(path);
        byte[] header = new byte[8];
        file.ReadExactly(header);
        if (header.AsSpan(0, 3).SequenceEqual("FLV"u8))
        {
            Trace.WriteLine($"[SparkContainer][ReadFlv] {path}");
            foreach (var packet in ReadFlv(file))
            {
                yield return packet;
            }

            yield break;
        }

        bool compressed = header.AsSpan(0, 3).SequenceEqual("CWS"u8);
        if (!compressed && !header.AsSpan(0, 3).SequenceEqual("FWS"u8))
        {
            throw new InvalidDataException("仅支持 FLV、FWS 和 CWS。");
        }

        long length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if (length < 15 || (!compressed && length != file.Length))
        {
            throw new InvalidDataException("SWF 文件长度无效。");
        }

        Trace.WriteLine($"[SparkContainer][ReadSwf] {path}");
        using var inflater = compressed ? new ZLibStream(file, CompressionMode.Decompress, leaveOpen: true) : null;
        using var reader = new BinaryReader((Stream?)inflater ?? file);
        foreach (var packet in ReadSwf(reader, length - 8))
        {
            yield return packet;
        }
    }

    private static IEnumerable<Packet> ReadFlv(FileStream file)
    {
        file.Position = 5;
        byte[] header = new byte[11];
        uint offset = ReadBigEndian(file, header);
        if (offset < 9 || offset > file.Length - 4)
        {
            throw new InvalidDataException("FLV 数据偏移无效。");
        }

        file.Position = offset;
        uint previousSize = 0;
        while (true)
        {
            if (ReadBigEndian(file, header) != previousSize)
            {
                throw new InvalidDataException("FLV 标签长度不匹配。");
            }

            if (file.Position == file.Length)
            {
                yield break;
            }

            file.ReadExactly(header);
            int size = (int)(BinaryPrimitives.ReadUInt32BigEndian(header) & 0xFFFFFF);
            if (size > file.Length - file.Position - 4)
            {
                throw new InvalidDataException("FLV 标签越界。");
            }

            previousSize = (uint)(11 + size);
            if (header[0] is not (8 or 9) || size <= 1)
            {
                file.Position += size;
                continue;
            }

            bool audio = header[0] == 8;
            int format = file.ReadByte();
            if (audio ? (format >> 4) is not (2 or 14) : (format & 15) != 2 || (format >> 4) is not (1 or 2 or 3))
            {
                file.Position += size - 1;
                continue;
            }

            uint milliseconds = (BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)) >> 8) | ((uint)header[7] << 24);
            yield return new Packet(audio, TimeSpan.FromMilliseconds(milliseconds), ReadData(file, size - 1));
        }
    }

    private static uint ReadBigEndian(Stream stream, byte[] buffer)
    {
        stream.ReadExactly(buffer, 0, 4);
        return BinaryPrimitives.ReadUInt32BigEndian(buffer);
    }

    private static IEnumerable<Packet> ReadSwf(BinaryReader reader, long remaining)
    {
        Stream stream = reader.BaseStream;
        int bits = reader.ReadByte() >> 3;
        int rectSize = (5 + 4 * bits + 7) / 8;
        if (remaining < rectSize + 4)
        {
            throw new InvalidDataException("SWF 帧头越界。");
        }

        Skip(stream, rectSize - 1);
        int rate = reader.ReadUInt16(); // FIXED8
        if (rate == 0)
        {
            throw new InvalidDataException("SWF 帧率为零。");
        }

        int frameCount = reader.ReadUInt16();
        remaining -= rectSize + 4;

        int frame = 0;
        int videoId = -1;
        bool mp3 = false;
        while (remaining >= 2)
        {
            int tag = reader.ReadUInt16();
            remaining -= 2;
            int size = tag & 63;
            if (size == 63)
            {
                if (remaining < 4)
                {
                    throw new InvalidDataException("SWF 长标签头越界。");
                }

                size = reader.ReadInt32();
                remaining -= 4;
            }

            if (size < 0 || size > remaining)
            {
                throw new InvalidDataException("SWF 标签越界。");
            }

            remaining -= size;
            var timestamp = TimeSpan.FromTicks((long)frame * 256 * TimeSpan.TicksPerSecond / rate);
            switch (tag >> 6)
            {
                case 0: // End
                    if (size != 0 || remaining != 0 || stream.ReadByte() != -1)
                    {
                        throw new InvalidDataException("SWF 结束位置无效。");
                    }

                    yield break;
                case 1: // ShowFrame
                    if (size != 0 || ++frame > frameCount)
                    {
                        throw new InvalidDataException("SWF 时间轴无效。");
                    }

                    break;
                case 60: // DefineVideoStream
                    if (size < 10)
                    {
                        throw new InvalidDataException("SWF 视频流头不完整。");
                    }

                    int id = reader.ReadUInt16();
                    Skip(stream, 7);
                    if (reader.ReadByte() == 2 && videoId < 0)
                    {
                        videoId = id;
                    }

                    Skip(stream, size - 10);
                    break;
                case 61: // VideoFrame
                    if (size < 4)
                    {
                        throw new InvalidDataException("SWF 视频帧头不完整。");
                    }

                    int streamId = reader.ReadUInt16();
                    reader.ReadUInt16(); // FrameNum is not a timeline position.
                    if (streamId == videoId && size > 4)
                    {
                        yield return new Packet(false, timestamp, ReadData(stream, size - 4));
                    }
                    else
                    {
                        Skip(stream, size - 4);
                    }

                    break;
                case 18: // SoundStreamHead
                case 45: // SoundStreamHead2
                    if (size < 4)
                    {
                        throw new InvalidDataException("SWF 音频流头不完整。");
                    }

                    reader.ReadByte();
                    mp3 = (reader.ReadByte() >> 4) == 2;
                    if (mp3 && size < 6)
                    {
                        throw new InvalidDataException("SWF MP3 流头不完整。");
                    }

                    Skip(stream, size - 2);
                    break;
                case 19 when mp3: // SoundStreamBlock
                    if (size < 4)
                    {
                        throw new InvalidDataException("SWF MP3 块头不完整。");
                    }

                    Skip(stream, 4); // SampleCount, SeekSamples
                    if (size > 4)
                    {
                        yield return new Packet(true, timestamp, ReadData(stream, size - 4));
                    }

                    break;
                default:
                    Skip(stream, size);
                    break;
            }
        }

        throw new InvalidDataException("缺少 SWF 结束标签。");
    }

    private static byte[] ReadData(Stream stream, int size)
    {
        if (size > 16 * 1024 * 1024)
        {
            throw new InvalidDataException("媒体包过大。");
        }

        byte[] data = new byte[size];
        stream.ReadExactly(data);
        return data;
    }

    private static void Skip(Stream stream, int size)
    {
        Span<byte> buffer = stackalloc byte[4096];
        while (size > 0)
        {
            int count = Math.Min(size, buffer.Length);
            stream.ReadExactly(buffer[..count]);
            size -= count;
        }
    }
}
