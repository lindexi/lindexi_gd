using System.Buffers.Binary;
using System.IO;
using MediaPlayerDemo.Subtitles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass]
public class EmbeddedSubtitleReaderTests
{
    /// <summary>验证容器中的语言、非零起始时间、持续时间和 UTF-8 正文。</summary>
    [TestMethod]
    [DataRow(".mkv")]
    [DataRow(".mp4")]
    public async Task LoadsTimedTextTrackAsync(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        await File.WriteAllBytesAsync(path, extension == ".mkv" ? Matroska() : Mp4());
        try
        {
            var track = (await EmbeddedSubtitleReader.LoadAsync(path)).Single();

            Assert.AreEqual("fra", track.Language);
            Assert.AreEqual(new Cue(TimeSpan.FromMilliseconds(1200), TimeSpan.FromMilliseconds(2700), "Café"), track.Cues.Single());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Matroska()
    {
        static byte[] Element(string id, byte[] data) =>
            [.. Convert.FromHexString(id), (byte)(0x40 | (data.Length >> 8)), (byte)data.Length, .. data];

        var header = Element("1A45DFA3", [.. Element("4282", "matroska"u8.ToArray()), .. Element("4287", [4]), .. Element("4285", [2])]);
        var info = Element("1549A966", [.. Element("2AD7B1", [0x1E, 0x84, 0x80]),
            .. Element("4D80", "Test"u8.ToArray()), .. Element("5741", "Test"u8.ToArray())]);
        var track = Element("AE", [.. Element("D7", [1]), .. Element("73C5", [1]), .. Element("83", [17]),
            .. Element("86", "S_TEXT/UTF8"u8.ToArray()), .. Element("22B59C", "fra"u8.ToArray())]);
        // 2 ms per tick: cluster 500 + relative 100, duration 750.
        var block = Element("A1", [0x81, 0, 100, 0, .. "Café"u8]);
        var group = Element("A0", [.. block, .. Element("9B", [2, 0xEE])]);
        var cluster = Element("1F43B675", [.. Element("E7", [1, 0xF4]), .. group]);
        return [.. header, .. Element("18538067", [.. info, .. Element("1654AE6B", track), .. cluster])];
    }

    private static byte[] Mp4()
    {
        static byte[] Words(params int[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        static byte[] Box(string type, byte[] data) => [.. Words(data.Length + 8), .. System.Text.Encoding.ASCII.GetBytes(type), .. data];

        var ftyp = Box("ftyp", [.. "isom"u8, .. Words(0), .. "isom3gp6"u8]);
        // One chunk: an empty tx3g sample followed by a length-prefixed UTF-8 sample.
        var mdat = Box("mdat", [0, 0, 0, 5, .. "Café"u8]);
        var matrix = Words(65536, 0, 0, 0, 65536, 0, 0, 0, 1 << 30);
        var mvhd = Box("mvhd", [.. Words(0, 0, 0, 1000, 2700, 65536, 1 << 24, 0, 0), .. matrix, .. new byte[24], .. Words(2)]);
        var tkhd = Box("tkhd", [.. Words(3, 0, 0, 1, 0, 2700, 0, 0, 0, 0), .. matrix, .. Words(320 << 16, 40 << 16)]);
        var mdhd = Box("mdhd", [.. Words(0, 0, 0, 1000, 2700), 0x1A, 0x41, 0, 0]);
        var hdlr = Box("hdlr", [.. Words(0, 0), .. "sbtl"u8, .. new byte[12], .. "French"u8, 0]);
        var dref = Box("dref", [.. Words(0, 1), .. Box("url ", Words(1))]);
        var font = Box("ftab", [0, 1, 0, 1, 5, .. "Serif"u8]);
        var tx3g = Box("tx3g", [.. Words(0, 1, 0), 1, 255, .. new byte[16], 0, 1, 0, 16, 255, 255, 255, 255, .. font]);
        var stbl = Box("stbl", [.. Box("stsd", [.. Words(0, 1), .. tx3g]), .. Box("stts", Words(0, 2, 1, 1200, 1, 1500)),
            .. Box("stsc", Words(0, 1, 1, 2, 1)), .. Box("stsz", Words(0, 0, 2, 2, 7)), .. Box("stco", Words(0, 1, ftyp.Length + 8))]);
        var minf = Box("minf", [.. Box("nmhd", Words(0)), .. Box("dinf", dref), .. stbl]);
        var trak = Box("trak", [.. tkhd, .. Box("mdia", [.. mdhd, .. hdlr, .. minf])]);
        return [.. ftyp, .. mdat, .. Box("moov", [.. mvhd, .. trak])];
    }
}
