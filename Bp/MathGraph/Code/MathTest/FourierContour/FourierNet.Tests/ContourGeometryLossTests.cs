using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class ContourGeometryLossTests
{
    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void GradientMatchesCentralDifferencesForEveryCoefficient(bool swapContours, bool reverse)
    {
        float[] predicted = [0.48f, 0.53f, 0.21f, -0.034f, 0.041f, 0.11f, 0.017f, 0.013f, 0.021f, -0.01f];
        float[] target = [0.51f, 0.49f, 0.23f, 0.016f, -0.018f, 0.15f, 0.024f, -0.02f, -0.013f, 0.018f];
        target = Reparameterize(target, 0.37, reverse);
        if (swapContours)
        {
            (predicted, target) = (target, predicted);
        }

        var gradient = new float[predicted.Length];
        Array.Fill(gradient, float.NaN);
        ContourGeometryLoss.Compute(predicted, target, gradient);

        for (int i = 0; i < predicted.Length; i++)
        {
            float original = predicted[i];
            float upper = original + 0.00001f;
            float lower = original - 0.00001f;
            predicted[i] = upper;
            double highLoss = Evaluate(predicted, target);
            predicted[i] = lower;
            double lowLoss = Evaluate(predicted, target);
            predicted[i] = original;

            Assert.AreEqual((highLoss - lowLoss) / ((double)upper - lower), gradient[i], 0.000002, $"Coefficient {i}");
        }
    }

    [TestMethod]
    public void EvaluationAndGradientModesReturnIdenticalLoss()
    {
        float[] predicted = [0.54f, 0.46f, 0.22f, 0, 0, 0.12f];
        float[] target = [0.5f, 0.5f, 0.2f, 0, 0, 0.1f];

        Assert.AreEqual(Evaluate(predicted, target), ContourGeometryLoss.Compute(predicted, target, new float[predicted.Length]));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SampleAlignedPhaseShiftAndReversalPreserveGeometry(bool reverse)
    {
        float[] target = [0.5f, 0.5f, 0.22f, 0.031f, 0.025f, 0.09f, 0.023f, 0.014f, 0.03f, -0.01f];
        float[] predicted = Reparameterize(target, 7 * Math.Tau / 64, reverse);

        Assert.AreEqual(0, Evaluate(predicted, target), 1e-14);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FractionalPhaseShiftOnThinContourHasSmallDiscretizationError(bool reverse)
    {
        float[] target = [0.5f, 0.5f, 0.36f, 0, 0, 0.004f];
        float[] predicted = Reparameterize(target, Math.Tau / 256, reverse);

        Assert.IsTrue(Evaluate(predicted, target) < 1e-9);
    }

    [TestMethod]
    public void RepeatedTraversalOfSameCircleHasOrderedGradient()
    {
        float[] target = [0, 0, 0.25f, 0, 0, 0.25f];
        // Three traversals give the same sampled vertex set because 3 and 128 are coprime.
        float[] predicted = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.25f, 0, 0, 0.25f];
        var gradient = new float[predicted.Length];
        ContourGeometryLoss.Compute(predicted, target, gradient);

        Assert.IsTrue(gradient[2] < -0.005f, "The almost coincident boundaries must still encourage the missing fundamental.");
    }

    [TestMethod]
    public void TranslatedPointsUseSquaredImageNormalizedCoordinates()
    {
        float[] predicted = [0.625f, 0.25f];
        float[] target = [0.5f, 0.5f];

        Assert.AreEqual(1.18 * 0.078125, Evaluate(predicted, target), 1e-14);
    }

    [TestMethod]
    public void CommonTranslationDoesNotChangeLoss()
    {
        float[] predicted = [0.375f, 0.5f, 0.25f, 0, 0, 0.125f];
        float[] target = [0.5f, 0.375f, 0.125f, 0, 0, 0.25f];
        double original = Evaluate(predicted, target);
        predicted[0] += 0.25f;
        target[0] += 0.25f;
        predicted[1] -= 0.125f;
        target[1] -= 0.125f;

        Assert.AreEqual(original, Evaluate(predicted, target), 1e-14);
    }

    [TestMethod]
    public void ClosingSegmentContributesToNearestBoundaryDistance()
    {
        float[] target = [0, 0, 0.25f, 0, 0, 0.25f];
        const double angle = Math.Tau / 128;
        float[] midpoint = [(float)(0.125 * (1 + Math.Cos(angle))), (float)(-0.125 * Math.Sin(angle))];

        // With a point contour, the reverse term is the mean squared vertex distance.
        // The forward term vanishes only if the closing edge is included and projected onto.
        double centerSquared = (double)midpoint[0] * midpoint[0] + (double)midpoint[1] * midpoint[1];
        double fundamental = 1.0 / ContourData.Order;
        double reverseTail = 0;
        for (int i = 0; i < 128; i++)
        {
            var (sin, cos) = Math.SinCos(i * angle);
            double x = 0.25 * cos - midpoint[0], y = 0.25 * sin - midpoint[1];
            reverseTail += Math.Pow(x * x + y * y, 3);
        }

        double expected = 0.5 * (0.25 * 0.25 + centerSquared + 0.15 * Math.Cbrt(reverseTail / 128))
            + 0.03 * (centerSquared + (1 + 2 * Math.Pow(fundamental, 4)) * 0.25 * 0.25);
        Assert.AreEqual(expected, Evaluate(midpoint, target), 1e-14);
    }

    [TestMethod]
    public void ThinContourRanksSmallOffsetAheadOfWrongShapeAndCollapse()
    {
        float[] target = [0.5f, 0.5f, 0.34f, 0, 0, 0.008f];
        float[] near = [0.5f, 0.502f, 0.34f, 0, 0, 0.008f];
        float[] wrongShape = [0.5f, 0.5f, 0.15f, 0, 0, 0.15f];
        float[] collapsed = [0.5f, 0.5f, 0, 0, 0, 0];

        Assert.IsTrue(Evaluate(near, target) < 0.01 * Math.Min(Evaluate(wrongShape, target), Evaluate(collapsed, target)));
    }

    [TestMethod]
    public void CollapsedPredictionCanExpandUsingReverseGradient()
    {
        float[] predicted = [0.5f, 0.5f, 0, 0, 0, 0];
        float[] target = [0.5f, 0.5f, 0.3f, 0, 0, 0.01f];
        var gradient = new float[predicted.Length];
        double initial = ContourGeometryLoss.Compute(predicted, target, gradient);
        for (int i = 0; i < predicted.Length; i++)
        {
            predicted[i] -= 0.1f * gradient[i];
        }

        Assert.IsTrue(Evaluate(predicted, target) < initial);
    }

    [TestMethod]
    public void HighestHarmonicContributesToGeometry()
    {
        float[] target = new float[2 + 4 * ContourData.Order];
        target[2] = target[5] = 0.2f;
        float[] predicted = (float[])target.Clone();
        predicted[^1] = 0.02f;

        Assert.IsTrue(Evaluate(predicted, target) > 1e-6);
    }

    [TestMethod]
    public void PerturbingHighestHarmonicMatchesCentralDifferenceAfterReversal()
    {
        float[] target = new float[2 + 4 * ContourData.Order];
        target[2] = 0.24f;
        target[5] = 0.11f;
        target[^2] = 0.008f;
        float[] predicted = Reparameterize(target, 0.37, true);
        predicted[0] = 0.021f;
        predicted[^1] += 0.013f;
        var gradient = new float[predicted.Length];
        ContourGeometryLoss.Compute(predicted, target, gradient);

        float original = predicted[^1];
        float upper = original + 0.000002f, lower = original - 0.000002f;
        predicted[^1] = upper;
        double highLoss = Evaluate(predicted, target);
        predicted[^1] = lower;
        double lowLoss = Evaluate(predicted, target);

        Assert.AreEqual((highLoss - lowLoss) / ((double)upper - lower), gradient[^1], 0.000002);
    }

    private static double Evaluate(float[] predicted, float[] target) =>
        ContourGeometryLoss.Compute(predicted, target, Span<float>.Empty);

    private static float[] Reparameterize(float[] coefficients, double phase, bool reverse)
    {
        var result = (float[])coefficients.Clone();
        for (int offset = 2, harmonic = 1; offset < result.Length; offset += 4, harmonic++)
        {
            var (sin, cos) = Math.SinCos(harmonic * phase);
            int direction = reverse ? -1 : 1;
            for (int axis = offset; axis < offset + 4; axis += 2)
            {
                result[axis] = (float)(coefficients[axis] * cos + coefficients[axis + 1] * sin);
                result[axis + 1] = (float)(direction * (coefficients[axis + 1] * cos - coefficients[axis] * sin));
            }
        }

        return result;
    }
}
