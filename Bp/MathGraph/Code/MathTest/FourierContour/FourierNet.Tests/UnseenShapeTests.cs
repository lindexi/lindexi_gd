using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class UnseenShapeTests
{
    private const int GridSide = 4;
    private const int CurveSamples = 192;
    private const double MaximumErrorRatio = 0.75;
    private const int MinimumImprovedImages = 12;

    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void ConvolutionalCheckpointImprovesUnseenShapeGeometryOverInitialization()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        string root = Path.Combine(Path.GetTempPath(), $"fouriernet-unseen-{Guid.NewGuid():N}");
        string trainingDirectory = Path.Combine(root, "train-and-auto-validation");
        string testDirectory = Path.Combine(root, "independent-test");
        string modelPath = Path.Combine(root, "model.bin");
        string reportPath = Path.Combine(root, "unseen-shapes.json");
        TestContext.WriteLine($"Unseen-shape artifacts: {root}");

        var trainingImages = CreateImages(trainingDirectory, [(64, 64), (72, 64), (64, 72)], copiesPerCell: 2,
            seed: 731, minExponent: 2.0, maxExponent: 2.3);
        var settings = new TrainingSettings(Epochs: 48, Seed: 42);
        var snapshots = new List<TrainingFrame>();
        var training = ContourTrainer.Train(trainingDirectory, modelPath, settings,
            onFrame: frame => CaptureFrame(frame, snapshots), cancellationToken: cancellationToken);
        var checkpoint = ContourModel.Load(modelPath);

        // The trainer has finished selecting and saving its checkpoint before the test images exist.
        var testImages = CreateImages(testDirectory, [(91, 67), (69, 97), (151, 107), (109, 157)], copiesPerCell: 1,
            seed: 2909, minExponent: 2.65, maxExponent: 2.95);
        var curve = snapshots.Select(frame => new Evaluation(
                frame.Epoch == 0 ? "untrained-model" : "epoch-snapshot", frame.Epoch, frame.TrainingLoss, frame.ValidationLoss,
                Evaluate(frame.Snapshot ?? throw new InvalidOperationException("Missing model snapshot."), testImages, cancellationToken)))
            .Append(new Evaluation("validation-selected-checkpoint", null, training.TrainingLoss, training.ValidationLoss,
                Evaluate(checkpoint, testImages, cancellationToken)))
            .ToArray();
        var baseline = curve[0];
        var trained = curve[^1];
        double errorRatio = trained.MeanError / baseline.MeanError;
        int improvedImages = trained.Images.Zip(baseline.Images).Count(pair => pair.First.Error < pair.Second.Error);
        var report = new
        {
            Metric = "Symmetric point-to-closed-polyline RMS in original pixel coordinates, divided by foreground bounding-box diagonal. Lower is better.",
            BaselineMeanError = baseline.MeanError,
            CheckpointMeanError = trained.MeanError,
            ErrorRatio = errorRatio,
            MaximumErrorRatio,
            ImprovedImages = improvedImages,
            MinimumImprovedImages,
            Settings = settings,
            Training = training,
            TrainingAndValidationInputs = trainingImages.Select(image => new { image.Path, image.Width, image.Height, image.Shape }),
            IndependentTestInputs = testImages.Select(image => new { image.Path, image.Width, image.Height, image.Shape, image.Reference }),
            Curve = curve
        };
        File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        TestContext.AddResultFile(reportPath);
        TestContext.WriteLine(FormattableString.Invariant(
            $"Independent test mean RMS: {baseline.MeanError:F4} -> {trained.MeanError:F4}; ratio: {errorRatio:P1}; improved: {improvedImages}/{testImages.Length}. Report: {reportPath}"));

        Assert.AreEqual(trainingImages.Length, training.TrainingImages + training.ValidationImages);
        Assert.IsTrue(training.TrainingImages > 0 && training.ValidationImages > 0, "Expected the automatic holdout to be nonempty.");
        Assert.AreEqual(settings.MaxInputSide, checkpoint.MaxInputSide);
        Assert.AreEqual(0, baseline.Epoch);
        Assert.IsTrue(double.IsFinite(errorRatio) && errorRatio <= MaximumErrorRatio && improvedImages >= MinimumImprovedImages,
            FormattableString.Invariant($"Expected at least 25% mean error reduction and improvement on at least {MinimumImprovedImages} images; got ratio {errorRatio:P1} and {improvedImages} improvements. See {reportPath}"));
    }

    private static void CaptureFrame(TrainingFrame frame, List<TrainingFrame> snapshots)
    {
        if (frame.Epoch is 0 or 12 or 24 or 36 or 48)
        {
            snapshots.Add(frame);
        }
    }

    private static GeneratedImage[] CreateImages(string directory, (int Width, int Height)[] sizes, int copiesPerCell,
        int seed, double minExponent, double maxExponent)
    {
        Directory.CreateDirectory(directory);
        var random = new Random(seed);
        var images = new GeneratedImage[GridSide * GridSide * copiesPerCell];
        for (int i = 0; i < images.Length; i++)
        {
            int cell = i % (GridSide * GridSide);
            var (width, height) = sizes[i % sizes.Length];
            var shape = new Superellipse(
                0.25 + cell % GridSide / 6.0 + Uniform(-0.02, 0.02),
                0.25 + cell / GridSide / 6.0 + Uniform(-0.02, 0.02),
                Uniform(0.13, 0.19), Uniform(0.13, 0.19), Uniform(minExponent, maxExponent));
            string path = Path.Combine(directory, $"shape-{i:D2}.png");
            WritePng(path, width, height, shape);
            var reference = new Point[CurveSamples];
            for (int j = 0; j < reference.Length; j++)
            {
                double angle = 2 * Math.PI * j / reference.Length;
                double x = Math.Cos(angle), y = Math.Sin(angle);
                double radius = Math.Pow(shape.PowerSum(x, y), -1 / shape.Exponent);
                reference[j] = new Point(width * (shape.X + shape.RadiusX * radius * x),
                    height * (shape.Y + shape.RadiusY * radius * y));
            }

            images[i] = new GeneratedImage(path, width, height, shape, reference);
        }

        return images;

        double Uniform(double min, double max) => min + (max - min) * random.NextDouble();
    }

    private static void WritePng(string path, int width, int height, Superellipse shape)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            double dy = ((y + 0.5) / height - shape.Y) / shape.RadiusY;
            for (int x = 0; x < width; x++)
            {
                double dx = ((x + 0.5) / width - shape.X) / shape.RadiusX;
                pixels[y * width + x] = shape.PowerSum(dx, dy) <= 1 ? byte.MaxValue : (byte)0;
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static ImageError[] Evaluate(ContourModel model, GeneratedImage[] images, CancellationToken cancellationToken)
    {
        var errors = new ImageError[images.Length];
        for (int i = 0; i < images.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var image = images[i];
            var prediction = ContourData.Decode(model.PredictImage(image.Path), CurveSamples)
                .Select(p => new Point(p.X * image.Width, p.Y * image.Height)).ToArray();
            double diagonal = 2 * Math.Sqrt(Square(image.Shape.RadiusX * image.Width) + Square(image.Shape.RadiusY * image.Height));
            double error = Math.Sqrt((MeanSquaredDistance(prediction, image.Reference) + MeanSquaredDistance(image.Reference, prediction)) / 2)
                / diagonal;
            errors[i] = new ImageError(image.Path, error, prediction);
        }

        return errors;
    }

    // Nearest points on segments make the score independent of the Fourier curve's phase and direction.
    private static double MeanSquaredDistance(Point[] points, Point[] polygon)
    {
        double sum = 0;
        foreach (var point in points)
        {
            double nearest = double.PositiveInfinity;
            var start = polygon[^1];
            foreach (var end in polygon)
            {
                double dx = end.X - start.X, dy = end.Y - start.Y;
                double lengthSquared = Square(dx) + Square(dy);
                double t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared, 0, 1);
                nearest = Math.Min(nearest, Square(point.X - start.X - t * dx) + Square(point.Y - start.Y - t * dy));
                start = end;
            }

            sum += nearest;
        }

        return sum / points.Length;
    }

    private static double Square(double value) => value * value;

    private readonly record struct Point(double X, double Y);

    private sealed record Superellipse(double X, double Y, double RadiusX, double RadiusY, double Exponent)
    {
        public double PowerSum(double x, double y) => Math.Pow(Math.Abs(x), Exponent) + Math.Pow(Math.Abs(y), Exponent);
    }

    private sealed record GeneratedImage(string Path, int Width, int Height, Superellipse Shape, Point[] Reference);

    private sealed record ImageError(string Path, double Error, Point[] Prediction);

    private sealed record Evaluation(string Stage, int? Epoch, double TrainingLoss, double ValidationLoss, ImageError[] Images)
    {
        public double MeanError => Images.Average(image => image.Error);
    }
}
