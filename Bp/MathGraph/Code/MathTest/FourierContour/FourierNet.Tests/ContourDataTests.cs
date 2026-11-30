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

    [DataTestMethod]
    [DataRow(0, 0.375)]
    [DataRow(1, 0.5)]
    public void MakeLabelUsesCenterOfLargestComponent(int coordinate, double expected)
    {
        var pixels = new float[ContourData.Side * ContourData.Side];
        pixels[0] = 1;
        for (int y = 12; y < 20; y++)
        {
            Array.Fill(pixels, 1f, y * ContourData.Side + 8, 8);
        }

        var coefficients = ContourData.MakeLabel(pixels);

        Assert.AreEqual(expected, (double)coefficients[coordinate], 1e-6);
    }

    [TestMethod]
    public void MakeLabelRejectsBlankImage()
    {
        var pixels = new float[ContourData.Side * ContourData.Side];

        Assert.ThrowsException<ArgumentException>(() => ContourData.MakeLabel(pixels));
    }
}
