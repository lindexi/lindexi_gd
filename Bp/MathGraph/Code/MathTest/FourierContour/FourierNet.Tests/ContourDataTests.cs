using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class ContourDataTests
{
    [DataTestMethod]
    [DataRow(0, 0.75, 0.875)]
    [DataRow(1, 0.375, 0.5)]
    [DataRow(2, 0.25, 0.625)]
    [DataRow(3, 0.625, 1.0)]
    public void DecodeUsesExpectedHarmonicOrder(int index, double expectedX, double expectedY)
    {
        var coefficients = new float[2 + 4 * ContourData.Order];
        new[] { 0.5f, 0.75f, 0.25f, -0.125f, 0.125f, -0.25f }.CopyTo(coefficients, 0);

        var point = ContourData.Decode(coefficients, 4)[index];

        Assert.AreEqual(0d, double.Hypot(point.X - expectedX, point.Y - expectedY), 1e-12);
    }

    [TestMethod]
    public void FormatFormulaKeepsHarmonicNumbersAndSigns()
    {
        var coefficients = new float[2 + 4 * ContourData.Order];
        coefficients[0] = 0.5f;
        coefficients[2] = -0.25f;
        coefficients[9] = 0.125f;

        string formula = ContourData.FormatFormula(coefficients);

        Assert.AreEqual("x(t) = 0.5 - 0.25 * cos(t)" + Environment.NewLine + "y(t) = 0 + 0.125 * sin(2 * t)", formula);
    }

    [STATestMethod]
    [DataRow(0, 0.375)]
    [DataRow(1, 0.5)]
    public void ReadLabelUsesCenterOfLargestComponent(int coordinate, double expected)
    {
        const int width = 64, height = 48;
        var pixels = new byte[width * height];
        pixels[width + 1] = 255;
        for (int y = 18; y < 30; y++)
        {
            Array.Fill(pixels, (byte)255, y * width + 16, 16);
        }

        using var image = new TempLabelImage(width, height, pixels);
        var coefficients = ContourData.ReadLabel(image.Path);

        Assert.AreEqual(expected, (double)coefficients[coordinate], 1e-6);
    }

    [STATestMethod]
    public void ReadLabelRejectsBlankImage()
    {
        const int width = 64, height = 48;
        using var image = new TempLabelImage(width, height, new byte[width * height]);

        Assert.ThrowsException<ArgumentException>(() => ContourData.ReadLabel(image.Path));
    }

    internal sealed class TempLabelImage : IDisposable
    {
        internal TempLabelImage(int width, int height, byte[] pixels)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"contour-label-{Guid.NewGuid():N}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8,
                null, pixels, width)));
            using var stream = File.Create(Path);
            encoder.Save(stream);
        }

        internal string Path { get; }

        public void Dispose() => File.Delete(Path);
    }
}
