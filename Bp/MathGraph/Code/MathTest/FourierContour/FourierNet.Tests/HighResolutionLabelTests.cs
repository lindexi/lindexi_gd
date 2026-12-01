using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class HighResolutionLabelTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReadLabelReconstructsKnownThinUCloserThanCoarseLabel(bool transparent)
    {
        const int width = 640, height = 384;
        (int X, int Y)[] vertices = [(117, 69), (125, 69), (125, 309), (515, 309),
            (515, 69), (523, 69), (523, 317), (117, 317)];
        var expected = vertices.Select(p => (X: (double)p.X / width, Y: (double)p.Y / height)).ToArray();
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool foreground = y >= 69 && y < 317 && x >= 117 && x < 523 &&
                    (x < 125 || x >= 515 || y >= 309);
                int offset = (y * width + x) * 4;
                byte gray = foreground || transparent ? (byte)0 : (byte)255;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = gray;
                pixels[offset + 3] = foreground || !transparent ? (byte)255 : (byte)0;
            }
        }

        string path = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"thin-u-{Guid.NewGuid():N}.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32,
            null, pixels, width * 4)));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        TestContext.WriteLine(path);

        // 两个轮廓都用 24 阶，避免把分辨率提升与阶数提升混在一起。
        var fine = ContourData.Decode(ContourData.ReadLabel(path), 1024);
        var coarseImage = ContourData.ReadNetworkImage(path, 32);
        var coarsePixels = Array.ConvertAll(coarseImage.Pixels, pixel => (byte)Math.Round(255 * pixel));
        using var coarseFile = new ContourDataTests.TempLabelImage(coarseImage.Width, coarseImage.Height, coarsePixels);
        var coarse = ContourData.Decode(ContourData.ReadLabel(coarseFile.Path), 1024);
        double fineError = BoundaryError(fine, expected);
        double coarseError = BoundaryError(coarse, expected);

        Assert.IsTrue(fineError < 0.008 && fineError < 0.5 * coarseError,
            $"Expected a lower boundary RMS error; high resolution: {fineError:F5}, coarse: {coarseError:F5}.");
    }

    [STATestMethod]
    [DataRow("1.png")]
    [DataRow("2.png")]
    [DataRow("a.png")]
    [DataRow("b.png")]
    [DataRow("c.png")]
    public void ReadLabelFollowsAssetForeground(string file)
    {
        string root = typeof(HighResolutionLabelTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        string path = Path.Combine(root, "Assets", file);
        var contour = ContourData.Decode(ContourData.ReadLabel(path), 1024);

        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        byte[] background = pixels[..4];
        int peak = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            peak = Math.Max(peak, Contrast(i));
        }

        var foreground = new bool[width * height];
        for (int i = 0; i < foreground.Length; i++)
        {
            foreground[i] = Contrast(i * 4) > peak / 2;
        }

        // 输出源前景及轮廓的分布，检测全背景或丢失主体的情况。
        int misses = 0;
        int radius = (int)Math.Ceiling(0.025 * Math.Max(width, height));
        foreach (var point in contour)
        {
            int x = (int)(point.X * width), y = (int)(point.Y * height);
            bool nearForeground = false;
            for (int row = Math.Max(0, y - radius); row <= Math.Min(height - 1, y + radius) && !nearForeground; row++)
            {
                for (int col = Math.Max(0, x - radius); col <= Math.Min(width - 1, x + radius) && !nearForeground; col++)
                {
                    nearForeground = foreground[row * width + col];
                }
            }
            if (!nearForeground) misses++;
        }

        int foregroundCount = foreground.Count(value => value);
        double area = contour.Select((point, i) =>
        {
            var next = contour[(i + 1) % contour.Length];
            return point.X * next.Y - next.X * point.Y;
        }).Sum() / 2;
        var source = Enumerable.Range(0, foreground.Length).Where(i => foreground[i]).ToArray();
        Assert.IsTrue(source.Length > 0, $"{file}: expected foreground in the source image.");
        var sourceBounds = (Left: source.Min(i => i % width) / (double)width,
            Top: source.Min(i => i / width) / (double)height,
            Right: (source.Max(i => i % width) + 1.0) / width,
            Bottom: (source.Max(i => i / width) + 1.0) / height);
        var bounds = (Left: contour.Min(p => p.X), Top: contour.Min(p => p.Y),
            Right: contour.Max(p => p.X), Bottom: contour.Max(p => p.Y));
        string diagnostic = $"{file}: {width}x{height}, corner BGRA={Convert.ToHexString(background)}, peak={peak}, " +
            $"foreground={foregroundCount}, misses={misses}, signed area={area:F5}, source={sourceBounds}, contour={bounds}";
        TestContext.WriteLine(diagnostic);
        const double boundsTolerance = 0.015;
        Assert.IsTrue(area > 0 && misses < contour.Length / 50 &&
            Math.Abs(bounds.Left - sourceBounds.Left) < boundsTolerance &&
            Math.Abs(bounds.Top - sourceBounds.Top) < boundsTolerance &&
            Math.Abs(bounds.Right - sourceBounds.Right) < boundsTolerance &&
            Math.Abs(bounds.Bottom - sourceBounds.Bottom) < boundsTolerance, diagnostic);

        int Contrast(int offset) => background[3] == 0 ? pixels[offset + 3] :
            Math.Max(Math.Abs(pixels[offset] - background[0]),
                Math.Max(Math.Abs(pixels[offset + 1] - background[1]), Math.Abs(pixels[offset + 2] - background[2])));
    }

    [TestMethod]
    public void DecodeAndFormatUseThe24thHarmonic()
    {
        var coefficients = new float[2 + 4 * 24];
        coefficients[^4] = 0.25f;

        Assert.AreEqual(0.25, ContourData.Decode(coefficients, 1)[0].X, 1e-12);
        StringAssert.Contains(ContourData.FormatFormula(coefficients), "cos(24 * t)");
    }

    [DataTestMethod]
    [DataRow(33)]
    [DataRow(34)]
    [DataRow(35)]
    [DataRow(94)]
    [DataRow(99)]
    public void DecodeAndFormatRejectUnsupportedLengths(int length)
    {
        var coefficients = new float[length];

        Assert.ThrowsException<ArgumentException>(() => ContourData.Decode(coefficients, 1));
        Assert.ThrowsException<ArgumentException>(() => ContourData.FormatFormula(coefficients));
    }

    private static double BoundaryError((double X, double Y)[] actual, (double X, double Y)[] expected)
    {
        return Math.Sqrt((MeanSquareDistance(actual, expected, 1) + MeanSquareDistance(expected, actual, 64)) / 2);

        static double MeanSquareDistance((double X, double Y)[] from, (double X, double Y)[] to, int samplesPerEdge)
        {
            double sum = 0;
            for (int i = 0; i < from.Length; i++)
            {
                for (int s = 0; s < samplesPerEdge; s++)
                {
                    var point = Lerp(from[i], from[(i + 1) % from.Length], (double)s / samplesPerEdge);
                    double best = double.PositiveInfinity;
                    for (int j = 0; j < to.Length; j++)
                    {
                        var a = to[j];
                        var b = to[(j + 1) % to.Length];
                        double dx = b.X - a.X, dy = b.Y - a.Y;
                        double lengthSquared = dx * dx + dy * dy;
                        double t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
                        var closest = Lerp(a, b, t);
                        double x = point.X - closest.X, y = point.Y - closest.Y;
                        best = Math.Min(best, x * x + y * y);
                    }
                    sum += best;
                }
            }
            return sum / (from.Length * samplesPerEdge);
        }

        static (double X, double Y) Lerp((double X, double Y) a, (double X, double Y) b, double t) =>
            (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }
}
