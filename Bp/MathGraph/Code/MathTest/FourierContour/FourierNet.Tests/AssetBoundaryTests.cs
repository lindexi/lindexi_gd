using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class AssetBoundaryTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void DefaultWpfTrainingMeasuresAssetOneAgainstOriginalBoundary()
    {
        string root = typeof(AssetBoundaryTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        string assets = Path.Combine(root, "Assets");
        string imagePath = Path.Combine(assets, "1.png");
        string results = Path.Combine(root, "artifacts", $"asset-boundary-{Guid.NewGuid():N}");
        Directory.CreateDirectory(results);
        string modelPath = Path.Combine(results, "model.bin");
        var cancellationToken = TestContext.CancellationTokenSource.Token;

        var source = ReadPixelBoundary(imagePath, out int width, out int height);
        Assert.IsTrue(source.Length > 0, "1.png must have a foreground boundary.");
        double span = Math.Max(source.Max(edge => Math.Max(edge.Start.X, edge.End.X)) - source.Min(edge => Math.Min(edge.Start.X, edge.End.X)),
            source.Max(edge => Math.Max(edge.Start.Y, edge.End.Y)) - source.Min(edge => Math.Min(edge.Start.Y, edge.End.Y)));
        Assert.IsTrue(span >= Math.Min(width, height) / 4.0, "The extracted boundary must cover the U, not just isolated pixels.");

        var settings = new TrainingSettings();
        var report = ContourTrainer.Train(assets, modelPath, settings, readLearningRate: () => settings.LearningRate,
            cancellationToken: cancellationToken);
        var prediction = ContourModel.Load(modelPath).PredictImage(imagePath);
        var reference = ContourData.ReadLabel(imagePath);
        var predicted = DecodeBoundary(prediction, width, height);
        var highResolution = DecodeBoundary(reference, width, height);
        var predictedToSource = Measure(predicted, source);
        var sourceToPredicted = Measure(source, predicted);
        var referenceToSource = Measure(highResolution, source);
        var sourceToReference = Measure(source, highResolution);

        // Scale the limits by the U's extent, not by the surrounding blank canvas.
        const double predictionRmsFraction = 0.05, predictionMaxFraction = 0.15;
        const double referenceRmsFraction = 0.01, referenceMaxFraction = 0.03;
        string diagnostic = string.Join(Environment.NewLine,
            $"Assets/1.png: {width}x{height}; {source.Length} source pixel edges; foreground span {span} px",
            settings.ToString(), report.ToString(),
            Format("Trained prediction", predictedToSource, sourceToPredicted, predictionRmsFraction, predictionMaxFraction),
            Format("High-resolution order-24 reference", referenceToSource, sourceToReference, referenceRmsFraction, referenceMaxFraction));
        string diagnosticPath = Path.Combine(results, "asset-boundary.txt");
        File.WriteAllText(diagnosticPath, diagnostic);
        TestContext.AddResultFile(diagnosticPath);
        TestContext.WriteLine(diagnostic);
        TestContext.WriteLine(diagnosticPath);

        Assert.IsTrue(Within(referenceToSource, referenceRmsFraction, referenceMaxFraction) &&
                      Within(sourceToReference, referenceRmsFraction, referenceMaxFraction), diagnostic);
        Assert.IsTrue(Within(predictedToSource, predictionRmsFraction, predictionMaxFraction) &&
                      Within(sourceToPredicted, predictionRmsFraction, predictionMaxFraction), diagnostic);

        bool Within(Distance error, double rmsFraction, double maxFraction) =>
            double.IsFinite(error.Rms) && double.IsFinite(error.Max) && error.Rms >= 0 && error.Max >= error.Rms &&
            error.Rms <= span * rmsFraction && error.Max <= span * maxFraction;

        string Format(string name, Distance toSource, Distance fromSource, double rmsFraction, double maxFraction) =>
            string.Create(CultureInfo.InvariantCulture,
                $"{name} [px]: curve -> source RMS {toSource.Rms:F2}, max {toSource.Max:F2}; source -> curve RMS {fromSource.Rms:F2}, max {fromSource.Max:F2}; per-direction limits RMS {span * rmsFraction:F2}, max {span * maxFraction:F2}");
    }

    private static Edge[] ReadPixelBoundary(string path, out int width, out int height)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
        int columns = width = bitmap.PixelWidth;
        int rows = height = bitmap.PixelHeight;
        var pixels = new byte[columns * rows * 4];
        bitmap.CopyPixels(pixels, columns * 4, 0);

        // The corner is background. Threshold at half peak contrast in the unscaled PNG.
        var contrast = new int[columns * rows];
        for (int i = 0; i < contrast.Length; i++)
        {
            int offset = i * 4;
            contrast[i] = pixels[3] == 0 ? pixels[offset + 3] : Math.Max(Math.Abs(pixels[offset] - pixels[0]),
                Math.Max(Math.Abs(pixels[offset + 1] - pixels[1]), Math.Abs(pixels[offset + 2] - pixels[2])));
        }

        int threshold = contrast.Max() / 2;
        // WPF predicts one outer contour. Exclude enclosed background, but retain the open U recess.
        var exterior = new bool[contrast.Length];
        var pending = new Queue<int>();
        for (int x = 0; x < columns; x++)
        {
            Visit(x, 0);
            Visit(x, rows - 1);
        }
        for (int y = 0; y < rows; y++)
        {
            Visit(0, y);
            Visit(columns - 1, y);
        }
        while (pending.TryDequeue(out int index))
        {
            int x = index % columns, y = index / columns;
            Visit(x - 1, y);
            Visit(x + 1, y);
            Visit(x, y - 1);
            Visit(x, y + 1);
        }

        var edges = new List<Edge>();
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                if (contrast[y * columns + x] <= threshold) continue;
                if (IsExterior(x, y - 1)) edges.Add(new(new(x, y), new(x + 1, y)));
                if (IsExterior(x, y + 1)) edges.Add(new(new(x, y + 1), new(x + 1, y + 1)));
                if (IsExterior(x - 1, y)) edges.Add(new(new(x, y), new(x, y + 1)));
                if (IsExterior(x + 1, y)) edges.Add(new(new(x + 1, y), new(x + 1, y + 1)));
            }
        }

        return edges.ToArray();

        bool InBounds(int x, int y) => x >= 0 && x < columns && y >= 0 && y < rows;
        bool IsExterior(int x, int y) => !InBounds(x, y) || exterior[y * columns + x];

        void Visit(int x, int y)
        {
            if (!InBounds(x, y)) return;
            int index = y * columns + x;
            if (exterior[index] || contrast[index] > threshold) return;
            exterior[index] = true;
            pending.Enqueue(index);
        }
    }

    private static Edge[] DecodeBoundary(float[] coefficients, int width, int height)
    {
        Assert.AreEqual(2 + 4 * 24, coefficients.Length, "Expected an order-24 contour.");
        Assert.IsTrue(Array.TrueForAll(coefficients, float.IsFinite), "Expected finite coefficients.");
        // Use the same closed 512-point polyline as the WPF preview.
        var points = ContourData.Decode(coefficients, 512).Select(p => new Point(p.X * width, p.Y * height)).ToArray();
        return points.Select((point, i) => new Edge(point, points[(i + 1) % points.Length])).ToArray();
    }

    private static Distance Measure(Edge[] from, Edge[] to)
    {
        double length = 0, sum = 0, max = 0;
        foreach (var edge in from)
        {
            Vector delta = edge.End - edge.Start;
            double edgeLength = delta.Length;
            // Sample at most one pixel apart and weight by arc length, not Fourier parameter speed.
            int steps = Math.Max(1, (int)Math.Ceiling(edgeLength));
            double weight = edgeLength / steps;
            for (int i = 0; i < steps; i++)
            {
                Point point = edge.Start + delta * ((i + 0.5) / steps);
                double nearest = double.PositiveInfinity;
                foreach (var target in to)
                {
                    Vector direction = target.End - target.Start;
                    Vector offset = point - target.Start;
                    double norm = direction.LengthSquared;
                    double t = norm > 0 ? Math.Clamp(Vector.Multiply(offset, direction) / norm, 0, 1) : 0;
                    nearest = Math.Min(nearest, (offset - t * direction).LengthSquared);
                }

                sum += weight * nearest;
                max = Math.Max(max, nearest);
            }
            length += edgeLength;
        }
        return new(Math.Sqrt(sum / length), Math.Sqrt(max));
    }

    private readonly record struct Edge(Point Start, Point End);
    private readonly record struct Distance(double Rms, double Max);
}
