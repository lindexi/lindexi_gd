using DotNetCampus.MediaPlayer.MediaFoundation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace SparkChecks;

[TestClass]
public class SparkDecoderTests
{
    private const string Black = "00010000000100000001000000010000";
    private const string White = "11101011111010111110101111101011";
    private const string Neutral = "1111111111111111";
    private readonly SparkDecoder _decoder = new();

    [TestMethod]
    public void RejectsPredictedFrameWithoutReference() =>
        Assert.ThrowsExactly<InvalidDataException>(() => _decoder.Decode(Frame(1, "1")));

    [TestMethod]
    public void RejectsTruncatedKeyFrames()
    {
        var key = Frame(0, "10011" + Black + Neutral);
        for (int i = 0; i < key.Length; i++)
            Assert.ThrowsExactly<InvalidDataException>(() => _decoder.Decode(key[..i]), $"Length={i}");
    }

    [TestMethod]
    public void RejectsCoefficientOutsideBlock() =>
        Assert.ThrowsExactly<InvalidDataException>(() => _decoder.Decode(
            Frame(0, "1" + "00010" + "00010000" + "0000011" + "1" + "111111" + "00000001")));

    [TestMethod]
    public void DisposableFrameDoesNotReplacePredictionReference()
    {
        Check(Frame(0, "10011" + Black + Neutral), 0);
        Check(Frame(2, "0000110011" + White + Neutral), 255);
        Check(Frame(1, "1"), 0);
        Check(Frame(1, "01110101"), 0);
        Check(Frame(1, "01001111" + string.Concat(Enumerable.Repeat("01110", 4))), 1);
    }

    [TestMethod]
    [DataRow("010000000000001")]
    [DataRow("1100000000000000001")]
    public void DecodesVersionOneEscapeLevels(string level)
    {
        Check(Frame(0, "10011" + Black + Neutral), 0);
        Check(Frame(1, "01001111" + string.Concat(Enumerable.Repeat("0000011" + level, 4)), 1), 1);
        Check(Frame(1, "1"), 1);
        Check(Frame(0, "10011" + White + Neutral, 1), 255);
    }

    private static byte[] Frame(int type, string data, int version = 0)
    {
        var bits = "00000000000000001" + Convert.ToString(version, 2).PadLeft(5, '0') +
            "00000000" + "000" + "0001000000010000" + Convert.ToString(type, 2).PadLeft(2, '0') + "0" + "00010" + "0" + data;
        return bits.PadRight((bits.Length + 7) / 8 * 8, '0').Chunk(8).Select(c => Convert.ToByte(new string(c), 2)).ToArray();
    }

    private void Check(byte[] packet, byte expected)
    {
        Assert.IsTrue(_decoder.Decode(packet));
        Assert.AreEqual((16, 16), (_decoder.Width, _decoder.Height));
        var pixels = Enumerable.Repeat(new byte[] { expected, expected, expected, 255 }, 256).SelectMany(pixel => pixel).ToArray();
        CollectionAssert.AreEqual(pixels, _decoder.Pixels);
    }
}
