using System.Reflection;
using System.Windows;
using FourierEpicycles.Wpf;
using FourierProjections.Wpf;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class FourierDecompositionTests
{
    private const double Tolerance = 1e-12;
    private const int MiddleOrder = 4;

    [TestMethod]
    public void BothDecompositionsMatchDecodeAcrossAnEntireCycle()
    {
        float[] coefficients = CreateCoefficients();
        var decoded = ContourData.Decode(coefficients, 137);

        for (int i = 0; i <= decoded.Length; i++)
        {
            double radians = Math.Tau * i / decoded.Length;
            var (x, y) = decoded[i % decoded.Length];
            var expected = new Point(x, y);
            var rotors = EpicycleGeometry.Evaluate(coefficients, radians);

            Assert.AreEqual(48, rotors.Count);
            AssertPoint(expected, rotors[^1].Tip, $"Epicycles at sample {i}");
            AssertPoint(expected, ProjectionGeometry.Evaluate(coefficients, radians), $"Projections at sample {i}");
        }
    }

    [TestMethod]
    public void MiddleEpicyclePairContinuesTheChainWithOppositeSignedRotations()
    {
        float[] coefficients = CreateCoefficients();
        int index = 2 * (MiddleOrder - 1);
        Point start = DecodeBeforeMiddleOrder(coefficients);

        var rotors = EpicycleGeometry.Evaluate(coefficients, Math.Tau / 16);
        var forward = rotors[index];
        var reverse = rotors[index + 1];

        Assert.AreEqual(new Point(0.375, 0.625), rotors[0].Center);
        Assert.AreEqual((MiddleOrder, +1), (forward.Order, forward.Direction));
        Assert.AreEqual((MiddleOrder, -1), (reverse.Order, reverse.Direction));
        AssertPoint(start, forward.Center, "Start of order 4");
        AssertPoint(forward.Tip, reverse.Center, "Joint between the order 4 rotors");
        // Order 4 is a quarter turn here; the two rotor displacements must not just cancel to the right sum.
        AssertPoint(start + new Vector(-0.078125, 0.078125), forward.Tip, "Forward rotor");
        AssertPoint(forward.Tip + new Vector(0.015625, -0.046875), reverse.Tip, "Reverse rotor");
        AssertPoint(start + new Vector(-0.0625, 0.03125), reverse.Tip, "Net contribution of order 4");
    }

    [STATestMethod]
    public void MiddleProjectionUsesSignedComponentsInBothRenderedRows()
    {
        float[] coefficients = CreateCoefficients();
        Point start = DecodeBeforeMiddleOrder(coefficients);
        var assembly = typeof(ProjectionGeometry).Assembly;
        // The WPF view consumes the internal Span overload. Read the steps it actually receives.
        var viewType = assembly.GetType("FourierProjections.Wpf.ProjectionView", throwOnError: true)!;
        var view = Activator.CreateInstance(viewType, nonPublic: true);
        viewType.GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(view, [coefficients, Math.Tau / 16, MiddleOrder]);
        var steps = (Array)viewType.GetField("_steps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view)!;
        int index = 2 * (MiddleOrder - 1);

        AssertProjectionStep(steps.GetValue(index)!, start.X, -0.0625, 0.125, "X");
        AssertProjectionStep(steps.GetValue(index + 1)!, start.Y, 0.03125, 0.09375, "Y");
    }

    internal static float[] CreateCoefficients()
    {
        var coefficients = new float[98];
        coefficients[0] = 0.375f;
        coefficients[1] = 0.625f;
        SetOrder(1, 0.25f, -0.125f, 0.0625f, 0.1875f);
        SetOrder(2, -0.0625f, 0.03125f, -0.125f, 0.09375f);
        SetOrder(MiddleOrder, 0.125f, -0.0625f, 0.09375f, 0.03125f);
        SetOrder(9, -0.03125f, 0.015625f, 0.0625f, -0.046875f);
        SetOrder(24, 0.015625f, 0.0078125f, -0.03125f, -0.0234375f);
        return coefficients;

        void SetOrder(int order, float a, float b, float c, float d)
        {
            int offset = 2 + 4 * (order - 1);
            (coefficients[offset], coefficients[offset + 1], coefficients[offset + 2], coefficients[offset + 3]) = (a, b, c, d);
        }
    }

    private static Point DecodeBeforeMiddleOrder(float[] coefficients)
    {
        var prefix = (float[])coefficients.Clone();
        int offset = 2 + 4 * (MiddleOrder - 1);
        Array.Clear(prefix, offset, prefix.Length - offset);
        var (x, y) = ContourData.Decode(prefix, 16)[1];
        return new Point(x, y);
    }

    private static void AssertProjectionStep(object step, double start, double real, double imaginary, string axis)
    {
        Assert.AreEqual(start, Read(nameof(start)), Tolerance, $"{axis} start");
        Assert.AreEqual(real, Read(nameof(real)), Tolerance, $"{axis} signed projection");
        Assert.AreEqual(imaginary, Read(nameof(imaginary)), Tolerance, $"{axis} perpendicular component");
        Assert.AreEqual(start + real, Read("sum"), Tolerance, $"{axis} accumulated projection");

        double Read(string name) => (double)step.GetType().GetProperty(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase)!.GetValue(step)!;
    }

    private static void AssertPoint(Point expected, Point actual, string context)
    {
        Assert.IsTrue((actual - expected).Length <= Tolerance, $"{context}: expected {expected}, actual {actual}");
    }
}
