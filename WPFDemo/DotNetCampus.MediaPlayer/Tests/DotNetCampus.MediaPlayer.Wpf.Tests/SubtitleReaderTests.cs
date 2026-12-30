using MediaPlayerDemo.Subtitles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass]
public class SubtitleReaderTests
{
    /// <summary>验证八种格式的时间单位、样式清理和换行。</summary>
    [TestMethod]
    [DataRow(".srt", "\uFEFF1\r\n00:00:01,200 --> 00:00:02,400\r\n<i>A</i>\r\nB")]
    [DataRow(".vtt", "WEBVTT\n\nNOTE ignored\n\nid\n00:01.200 --> 00:02.400 align:start\n<c.red>A</c>\nB")]
    [DataRow(".ass", "[Events]\nFormat: Layer, Start, End, Text\nDialogue: 0,0:00:01.20,0:00:02.40,{\\i1}A\\NB")]
    [DataRow(".ssa", "Dialogue: Marked=0,0:00:01.20,0:00:02.40,Default,,0,0,0,,A\\nB")]
    [DataRow(".sub", "{1}{1}30.0\n{36}{72}{y:i}A|B")]
    [DataRow(".sub", "[SUBTITLE]\n00:00:01.20,00:00:02.40\nA[br]B")]
    [DataRow(".mpl", "[12][24]/A|/B")]
    [DataRow(".lrc", "[00:01.20]A\n[00:02.40]", "A")]
    public void ParsesTimedText(string extension, string text, string expected = "A\nB")
    {
        var cues = SubtitleReader.Parse(text, extension);

        Assert.AreEqual(new Cue(TimeSpan.FromMilliseconds(1200), TimeSpan.FromMilliseconds(2400), expected), cues.Single());
    }

    /// <summary>验证损坏的时间轴和正文不会混入相邻字幕。</summary>
    [TestMethod]
    public void SkipsBrokenTimelineBetweenValidCues()
    {
        var cues = SubtitleReader.Parse("00:00:00,000 --> 00:00:01,000\nA\n\nbad --> time\nignored\n\n00:00:02,000 --> 00:00:03,000\nB", ".srt");

        CollectionAssert.AreEqual(new[] { "A", "B" }, cues.Select(cue => cue.Text).ToArray());
    }

    /// <summary>验证坏行不影响后续字幕，未声明帧率时使用 25 fps。</summary>
    [TestMethod]
    public void SkipsInvalidFramesAndUsesDefaultRate()
    {
        var cues = SubtitleReader.Parse("broken\n{50}{25}invalid\n{25}{50}valid", ".sub");

        Assert.AreEqual(new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "valid"), cues.Single());
    }

    /// <summary>验证同一时间戳共享结束时间，最后一句保留五秒。</summary>
    [TestMethod]
    public void LyricsEndAtNextDistinctTimestamp()
    {
        var cues = SubtitleReader.Parse("[00:03][00:01]A\n[00:01]B", ".lrc");

        CollectionAssert.AreEqual(new[]
        {
            new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "A"),
            new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "B"),
            new Cue(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8), "A")
        }, cues.ToArray());
    }

    /// <summary>验证整份字幕损坏时能定位到原始行。</summary>
    [TestMethod]
    public void ReportsFirstBrokenTimeline()
    {
        var error = Assert.ThrowsExactly<FormatException>(() => SubtitleReader.Parse("1\nbad --> time\nA", ".srt"));

        StringAssert.Contains(error.Message, "Format=SRT Line=2 Text=bad --> time");
    }

    /// <summary>验证空输入不作为损坏字幕处理。</summary>
    [TestMethod]
    public void EmptyInputReturnsNoCues()
    {
        Assert.AreEqual(0, SubtitleReader.Parse(string.Empty, ".srt").Count);
    }
}
