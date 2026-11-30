using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class NetworkImageTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReadNetworkImagePreservesSmallOddImageAndSeparatesForeground(bool transparent)
    {
        const int width = 19, height = 13;
        string path = SaveImage(width, height, (x, y) => x == 4 && y == 7, transparent);
        var expected = new float[width * height];
        expected[7 * width + 4] = 1;

        var image = ContourData.ReadNetworkImage(path, 32);

        Assert.AreEqual((width, height), (image.Width, image.Height));
        CollectionAssert.AreEqual(expected, image.Pixels);
    }

    [STATestMethod]
    [DataRow(513, 255, 129, 129, 64)]
    [DataRow(255, 513, 129, 64, 129)]
    [DataRow(1025, 513, 1024, 1024, 512)]
    public void ReadNetworkImageCapsLongSideProportionally(int width, int height, int maxSide, int expectedWidth, int expectedHeight)
    {
        string path = SaveImage(width, height, (x, y) => x == width / 2 && y == height / 2);

        var image = ContourData.ReadNetworkImage(path, maxSide);

        Assert.AreEqual((expectedWidth, expectedHeight, expectedWidth * expectedHeight),
            (image.Width, image.Height, image.Pixels.Length));
    }

    [TestMethod]
    [DataRow(31)]
    [DataRow(1025)]
    public void ReadNetworkImageRejectsLongSideLimitOutsideRange(int maxSide)
    {
        var exception = Assert.ThrowsException<ArgumentOutOfRangeException>(
            () => ContourData.ReadNetworkImage("unused.png", maxSide));

        Assert.AreEqual(nameof(maxSide), exception.ParamName);
    }

    [STATestMethod]
    public void ReadNetworkImageAtHigherResolutionDistinguishesDetailsLostAt32Pixels()
    {
        const int width = 128, height = 64;
        // 两个单像素凸起在长边缩到 32 像素时落入同一采样格。
        static bool Shape(int x, int y, int tip) =>
            (x >= 16 && x < 112 && y >= 16 && y < 48) || (x == tip && y == 15);

        string first = SaveImage(width, height, (x, y) => Shape(x, y, 41));
        string second = SaveImage(width, height, (x, y) => Shape(x, y, 42));

        var fineFirst = ContourData.ReadNetworkImage(first, width);
        var fineSecond = ContourData.ReadNetworkImage(second, width);

        CollectionAssert.AreEqual(ContourData.ReadNetworkImage(first, 32).Pixels,
            ContourData.ReadNetworkImage(second, 32).Pixels);
        int row = 15 * width;
        Assert.AreEqual((1f, 0f, 0f, 1f),
            (fineFirst.Pixels[row + 41], fineFirst.Pixels[row + 42], fineSecond.Pixels[row + 41], fineSecond.Pixels[row + 42]));
    }

    private string SaveImage(int width, int height, Func<int, int, bool> isForeground, bool transparent = false)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = (y * width + x) * 4;
                bool foreground = isForeground(x, y);
                byte gray = foreground ? (byte)0 : (byte)255;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = gray;
                pixels[offset + 3] = foreground || !transparent ? (byte)255 : (byte)0;
            }
        }

        string path = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"network-image-{Guid.NewGuid():N}.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32,
            null, pixels, width * 4)));
        using var stream = File.Create(path);
        encoder.Save(stream);
        TestContext.WriteLine(path);
        return path;
    }
}
