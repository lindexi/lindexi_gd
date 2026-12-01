namespace MathGraph.OperatorVsExpansion;

/// <summary>Maximum absolute errors in the scoring inputs and the expanded model gradient.</summary>
public sealed record DerivativeErrors(double Residual, double ExistingJacobian, double AddedJacobian, double ExpandedGradient);

/// <summary>Checks the scoring Jacobians and the trained-family reverse pass independently of the optimizer.</summary>
public static class DerivativeAudit
{
    /// <summary>Checks the original graph and both orientations of an expanded graph with nonzero quadratic coefficients.</summary>
    public static DerivativeErrors Run()
    {
        Sample[] samples = [new(-0.73, 0.31, 1), new(0.28, -0.81, 0), new(0.93, 0.14, -1)];
        var root = Network.Create(37);
        var linearization = root.Linearize(samples, root.Graph.Leaves);
        double residual = 0, existing = 0, added = 0, expanded = 0;
        for (int row = 0; row < samples.Length; row++)
        {
            var sample = samples[row];
            residual = MaxError(residual, linearization.Residual[row], sample.Y - root.Predict(sample));
            for (int p = 0; p < root.ParameterCount; p++)
                existing = MaxError(existing, linearization.Existing[row, p], Difference(root, sample, p));
            foreach (var (point, matrix) in linearization.Added)
            {
                var model = root.Fork(operatorPoint: point);
                for (int o = 0; o < matrix.GetLength(1); o++)
                    added = MaxError(added, matrix[row, o], Difference(model, sample, root.ParameterCount + o));
            }
            foreach (string point in new[] { "A", "C" })
            {
                var model = root.Fork(point, point + "/C", 37);
                for (int o = 0; o < model.QuadraticCount; o++) model.Weights[^(o + 1)] = 0.27 - 0.41 * o;
                var gradient = model.PredictionGradient(sample);
                for (int p = 0; p < gradient.Length; p++)
                    expanded = MaxError(expanded, gradient[p], Difference(model, sample, p));
            }
        }
        return new(residual, existing, added, expanded);
    }

    private static double MaxError(double maximum, double actual, double expected) => Math.Max(maximum, Math.Abs(actual - expected));

    private static double Difference(Network model, Sample sample, int index)
    {
        const double h = 1e-6;
        double original = model.Weights[index];
        model.Weights[index] = original + h;
        double plus = model.Predict(sample);
        model.Weights[index] = original - h;
        double minus = model.Predict(sample);
        model.Weights[index] = original;
        return (plus - minus) / (2 * h);
    }
}
