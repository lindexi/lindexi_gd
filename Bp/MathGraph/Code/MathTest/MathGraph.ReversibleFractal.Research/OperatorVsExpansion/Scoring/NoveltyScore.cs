using System.Resources;

namespace MathGraph.OperatorNovelty;

/// <summary>Measures the local loss improvement available only to newly added parameters.</summary>
public static class NoveltyScore
{
    private const double MachineEpsilon = 2.2204460492503131e-16;
    private static readonly ResourceManager Errors = new("MathGraph.OperatorNovelty.ScoreErrors", typeof(NoveltyScore).Assembly);

    /// <summary>Returns the squared residual projection onto the novel column space, divided by the sample count.</summary>
    /// <param name="residual">Target minus task prediction, one entry per training sample.</param>
    /// <param name="existing">Task Jacobian for the original parameters, with one row per training sample.</param>
    /// <param name="added">Task Jacobian for the new parameters, with one row per training sample.</param>
    /// <exception cref="ArgumentNullException">An input is null.</exception>
    /// <exception cref="ArgumentException">The residual is empty, row counts differ, or an entry is non-finite.</exception>
    public static double Compute(double[] residual, double[,] existing, double[,] added)
    {
        ArgumentNullException.ThrowIfNull(residual);
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(added);

        int samples = residual.Length;
        if (samples == 0)
        {
            throw InputError("EmptyResidual", nameof(residual));
        }

        foreach (double value in residual)
        {
            if (!double.IsFinite(value))
            {
                throw InputError("NonFiniteInput", nameof(residual));
            }
        }

        var originalColumns = NormalizeColumns(existing, samples, nameof(existing));
        var addedColumns = NormalizeColumns(added, samples, nameof(added));
        var basis = new List<double[]>();
        ExtendBasis(originalColumns, samples, basis);
        int originalRank = basis.Count;
        ExtendBasis(addedColumns, samples, basis);

        double projectedNorm = 0;
        for (int i = originalRank; i < basis.Count; i++)
        {
            double projection = Dot(basis[i], residual);
            if (!double.IsFinite(projection))
            {
                // A power-of-two reduction bounds the sum of even int.MaxValue products.
                const int overflowScaleExponent = 32;
                projection = Math.ScaleB(Dot(basis[i], residual, Math.ScaleB(1, -overflowScaleExponent)), overflowScaleExponent);
            }

            projectedNorm = double.Hypot(projectedNorm, projection);
        }

        double rms = projectedNorm / Math.Sqrt(samples);
        return rms * rms;
    }

    private static ArgumentException InputError(string key, string parameterName) =>
        new(Errors.GetString(key), parameterName);

    private static double[][] NormalizeColumns(double[,] matrix, int samples, string parameterName)
    {
        if (matrix.GetLength(0) != samples)
        {
            throw InputError("RowCountMismatch", parameterName);
        }

        var columns = new double[matrix.GetLength(1)][];
        for (int j = 0; j < columns.Length; j++)
        {
            var column = new double[samples];
            double max = 0;
            for (int i = 0; i < samples; i++)
            {
                double value = matrix[i, j];
                if (!double.IsFinite(value))
                {
                    throw InputError("NonFiniteInput", parameterName);
                }

                column[i] = value;
                max = Math.Max(max, Math.Abs(value));
            }

            if (max > 0)
            {
                // Scaling before forming the norm avoids squaring extreme raw Jacobian entries.
                Divide(column, max);
                Divide(column, Math.Sqrt(Dot(column, column)));
            }

            columns[j] = column;
        }

        return columns;
    }

    private static void ExtendBasis(double[][] columns, int samples, List<double[]> basis)
    {
        if (columns.Length == 0 || basis.Count == samples)
        {
            return;
        }

        double tolerance = 32 * MachineEpsilon * Math.Max(samples, columns.Length);
        double toleranceSquared = tolerance * tolerance;
        foreach (var column in columns)
        {
            Reorthogonalize(column, basis);
        }

        for (int next = 0; next < columns.Length && basis.Count < samples; next++)
        {
            int pivot = next;
            double largest = 0;
            for (int j = next; j < columns.Length; j++)
            {
                double normSquared = Dot(columns[j], columns[j]);
                if (normSquared > largest)
                {
                    pivot = j;
                    largest = normSquared;
                }
            }

            if (largest <= toleranceSquared)
            {
                break;
            }

            (columns[next], columns[pivot]) = (columns[pivot], columns[next]);
            var direction = columns[next];
            Reorthogonalize(direction, basis);
            double normSquaredAfterReorthogonalization = Dot(direction, direction);
            if (normSquaredAfterReorthogonalization <= toleranceSquared)
            {
                continue;
            }

            Divide(direction, Math.Sqrt(normSquaredAfterReorthogonalization));
            basis.Add(direction);
            for (int j = next + 1; j < columns.Length; j++)
            {
                RemoveProjection(columns[j], direction);
                RemoveProjection(columns[j], direction);
            }
        }
    }

    private static void Reorthogonalize(double[] column, List<double[]> basis)
    {
        // A second pass suppresses leakage that could be amplified by normalizing a small direction.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (var direction in basis)
            {
                RemoveProjection(column, direction);
            }
        }
    }

    private static void RemoveProjection(double[] column, double[] direction)
    {
        double coefficient = Dot(direction, column);
        for (int i = 0; i < column.Length; i++)
        {
            column[i] = Math.FusedMultiplyAdd(-coefficient, direction[i], column[i]);
        }
    }

    private static void Divide(double[] vector, double divisor)
    {
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] /= divisor;
        }
    }

    private static double Dot(double[] left, double[] right, double rightScale = 1)
    {
        double sum = 0;
        double correction = 0;
        double correctionRemainder = 0;
        for (int i = 0; i < left.Length; i++)
        {
            double product = left[i] * (right[i] * rightScale);
            double error = AddAndGetError(ref sum, product);
            correctionRemainder += AddAndGetError(ref correction, error);
        }

        return (sum + correction) + correctionRemainder;
    }

    private static double AddAndGetError(ref double sum, double value)
    {
        double next = sum + value;
        double error = Math.Abs(sum) >= Math.Abs(value)
            ? (sum - next) + value
            : (value - next) + sum;
        sum = next;
        return error;
    }
}
