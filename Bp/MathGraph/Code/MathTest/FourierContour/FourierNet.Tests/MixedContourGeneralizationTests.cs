using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class MixedContourGeneralizationTests
{
    private const int CurveSamples = 256;
    private const int PoolSeed = 1731, TestSeed = 3907;
    private const int PoolPerShape = 15, TestPerShape = 12;

    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void ValidationSelectedV4ReportsIndependentMixedShapeGeometry()
    {
        string root = Path.Combine(TestContext.TestRunResultsDirectory ?? Path.GetTempPath(), $"mixed-contours-{Guid.NewGuid():N}");
        string report = Run(root, TestContext.WriteLine, TestContext.CancellationTokenSource.Token);
        TestContext.AddResultFile(report);
        TestContext.AddResultFile(Path.Combine(root, "v4.bin"));
    }

    internal static string Run(string root, Action<string> log, CancellationToken cancellationToken,
        Func<string, string, TrainingSettings, CancellationToken, TrainingReport>? trainV3 = null,
        Func<string, string, TrainingSettings, CancellationToken, TrainingReport>? trainV4 = null,
        Func<string, Func<string, float[]>>? loadV3 = null)
    {
        string train = Path.Combine(root, "original-pool");
        var pool = Generate(train, PoolPerShape, PoolSeed, [(64, 64), (76, 68), (68, 76)]);
        var settings = new TrainingSettings(Epochs: 24, Seed: 42, MaxInputSide: 96);
        var shuffled = pool.OrderBy(sample => sample.Path, StringComparer.Ordinal).ToArray();
        new Random(settings.Seed).Shuffle(shuffled);
        int validationCount = pool.Length / 5;
        var validating = shuffled[..validationCount];
        var training = shuffled[validationCount..];
        Point[] mean = MeanContour(training);
        var models = new List<(string Name, Func<string, float[]> Predict, TrainingReport Report, double Seconds)>();
        if (trainV3 is not null)
        {
            Train("v3", 3, trainV3);
        }

        Train("v4", 4, trainV4 ?? ((input, output, options, token) =>
            ContourTrainer.Train(input, output, options, cancellationToken: token)));

        // Neither trainer can access these images during checkpoint selection: they do not yet exist.
        var testing = Generate(Path.Combine(root, "test"), TestPerShape, TestSeed, [(91, 81), (83, 97), (105, 87)]);
        var evaluations = new List<Evaluation> { Evaluate("training-mean", image => InPixels(mean, image)) };
        foreach (var (name, model, _, _) in models)
        {
            evaluations.Add(Evaluate(name, image => InPixels(ContourData.Decode(model(image.Path), CurveSamples)
                .Select(point => new Point(point.X, point.Y)).ToArray(), image)));
        }

        string reportPath = Path.Combine(root, "mixed-contours.json");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new
        {
            Metric = "Symmetric arc-length-sampled point-to-closed-polyline RMS divided by reference bounding-box diagonal; filled polygon IoU on a 2x pixel grid over both full outlines (even-odd fill). P10/P90 are nearest-rank across images.",
            Baseline = "Unconditional mean of analytic training outlines in normalized canvas coordinates, starting at each leftmost vertex and sampled by arc length.",
            Settings = settings,
            Seeds = new { Pool = PoolSeed, SplitAndTraining = settings.Seed, Test = TestSeed },
            PerShape = new { Pool = PoolPerShape, Test = TestPerShape },
            Splits = new
            {
                Train = training.Select(image => Path.GetFileName(image.Path)),
                Validation = validating.Select(image => Path.GetFileName(image.Path)),
                Test = testing.Select(image => Path.GetFileName(image.Path))
            },
            Checkpoints = models.Select(model => new { model.Name, model.Report, TrainingSeconds = model.Seconds }),
            Evaluations = evaluations
        }, new JsonSerializerOptions { WriteIndented = true }));

        foreach (var evaluation in evaluations)
        {
            foreach (var group in evaluation.Groups)
            {
                log(FormattableString.Invariant($"{evaluation.Name} {group.Shape,-8} n={group.Count,2} IoU={group.MeanIoU:F4} P10={group.P10IoU:F4} RMS={group.MeanRms:F4} P90={group.P90Rms:F4}"));
            }
        }

        return reportPath;

        void Train(string name, int expectedVersion, Func<string, string, TrainingSettings, CancellationToken, TrainingReport> fit)
        {
            string path = Path.Combine(root, $"{name}.bin");
            var timer = Stopwatch.StartNew();
            var report = fit(train, path, settings, cancellationToken);
            timer.Stop();
            Assert.IsFalse(report.UsesIndependentValidation);
            Assert.AreEqual(training.Length, report.TrainingImages);
            Assert.AreEqual(validating.Length, report.ValidationImages);
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                Assert.AreEqual(0x544E4346, reader.ReadInt32());
                Assert.AreEqual(expectedVersion, reader.ReadInt32(), $"Unexpected format for {name}.");
            }
            var predict = expectedVersion == 3 && loadV3 is not null ? loadV3(path) : ContourModel.Load(path).PredictImage;
            models.Add((name, predict, report, timer.Elapsed.TotalSeconds));
            log(FormattableString.Invariant($"{name} training: {timer.Elapsed.TotalSeconds:F2}s"));
        }

        Evaluation Evaluate(string name, Func<Sample, Point[]> predict)
        {
            var results = testing.Select(image =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Point[] prediction = predict(image);
                double dx = image.Outline.Max(p => p.X) - image.Outline.Min(p => p.X);
                double dy = image.Outline.Max(p => p.Y) - image.Outline.Min(p => p.Y);
                double rms = Math.Sqrt((MeanSquaredDistance(image.Outline, prediction) +
                    MeanSquaredDistance(prediction, image.Outline)) / 2 / (dx * dx + dy * dy));
                double iou = IntersectionOverUnion(image.Outline, prediction);
                Assert.IsTrue(double.IsFinite(rms) && double.IsFinite(iou), $"{name}: {image.Path}");
                return new Score(Path.GetFileName(image.Path), image.Shape, iou, rms);
            }).ToArray();
            var groups = results.GroupBy(x => x.Shape).Select(x => Summarize(x.Key, x))
                .Prepend(Summarize("All", results)).ToArray();
            return new Evaluation(name, groups, results);
        }
    }

    private static Sample[] Generate(string directory, int perShape, int seed, (int Width, int Height)[] sizes)
    {
        Directory.CreateDirectory(directory);
        var random = new Random(seed);
        var samples = new List<Sample>();
        string[] kinds = ["Capsule", "Ellipse", "U", "L", "Star"];
        foreach (string kind in kinds)
        {
            for (int i = 0; i < perShape; i++)
            {
                var (width, height) = sizes[(i + samples.Count / perShape) % sizes.Length];
                double angle = Math.Tau * (i + Uniform(0.15, 0.85)) / perShape;
                double a = Math.Min(width, height) * Uniform(0.23, 0.32);
                double thickness = Uniform(0.22, 0.57);
                double cx = width * Uniform(0.41, 0.59), cy = height * Uniform(0.41, 0.59);
                var (sin, cos) = Math.SinCos(angle);
                var outline = LocalOutline(kind, thickness).Select(p => new Point(
                    cx + a * (p.X * cos - p.Y * sin), cy + a * (p.X * sin + p.Y * cos))).ToArray();
                string path = Path.Combine(directory, $"{kind}-{i:D2}.png");
                WritePng(path, width, height, outline);
                samples.Add(new Sample(path, kind, width, height, outline));
            }
        }
        return samples.ToArray();

        double Uniform(double min, double max) => min + (max - min) * random.NextDouble();
    }

    private static Point[] LocalOutline(string kind, double t) => kind switch
    {
        "Capsule" => Enumerable.Range(0, 65).Select(i => Arc(i, -Math.PI / 2, 1 - t, t, t))
            .Concat(Enumerable.Range(0, 65).Select(i => Arc(i, Math.PI / 2, t - 1, t, t))).ToArray(),
        "Ellipse" => Enumerable.Range(0, 128).Select(i => Arc(i, 0, 0, 1, t)).ToArray(),
        "U" => [new(-1, -0.85), new(t - 1, -0.85), new(t - 1, 0.85 - t), new(1 - t, 0.85 - t),
            new(1 - t, -0.85), new(1, -0.85), new(1, 0.85), new(-1, 0.85)],
        "L" => [new(-0.8, -0.9), new(t - 0.8, -0.9), new(t - 0.8, 0.9 - t), new(0.8, 0.9 - t),
            new(0.8, 0.9), new(-0.8, 0.9)],
        "Star" => Enumerable.Range(0, 10).Select(i =>
        {
            double radius = i % 2 == 0 ? 1 : 0.28 + 0.7 * t;
            return new Point(radius * Math.Cos(i * Math.PI / 5), radius * Math.Sin(i * Math.PI / 5));
        }).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static Point Arc(int i, double start, double cx, double rx, double ry)
    {
        var (sin, cos) = Math.SinCos(start + Math.PI * i / 64);
        return new Point(cx + rx * cos, ry * sin);
    }

    private static void WritePng(string path, int width, int height, Point[] outline)
    {
        var pixels = new byte[width * height];
        var crossings = new double[outline.Length];
        for (int y = 0; y < height; y++)
        {
            int count = Crossings(outline, y + 0.5, crossings);
            for (int i = 0; i < count; i += 2)
            {
                int left = Math.Clamp((int)Math.Ceiling(crossings[i] - 0.5), 0, width);
                int right = Math.Clamp((int)Math.Ceiling(crossings[i + 1] - 0.5), 0, width);
                Array.Fill(pixels, byte.MaxValue, y * width + left, right - left);
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static Point[] MeanContour(Sample[] training)
    {
        var mean = new Point[CurveSamples];
        foreach (var image in training)
        {
            var points = image.Outline.Select(p => new Point(p.X / image.Width, p.Y / image.Height)).ToArray();
            int start = Enumerable.Range(0, points.Length).MinBy(i => points[i].X);
            points = Resample([.. points[start..], .. points[..start]]);
            for (int i = 0; i < mean.Length; i++)
            {
                mean[i].X += points[i].X / training.Length;
                mean[i].Y += points[i].Y / training.Length;
            }
        }
        return mean;
    }

    private static Point[] InPixels(Point[] points, Sample image) =>
        points.Select(p => new Point(p.X * image.Width, p.Y * image.Height)).ToArray();

    private static Point[] Resample(Point[] polygon)
    {
        var lengths = new double[polygon.Length + 1];
        for (int i = 0; i < polygon.Length; i++)
        {
            lengths[i + 1] = lengths[i] + (polygon[(i + 1) % polygon.Length] - polygon[i]).Length;
        }
        var points = new Point[CurveSamples];
        for (int i = 0, edge = 0; i < points.Length; i++)
        {
            double distance = lengths[^1] * i / points.Length;
            while (edge < polygon.Length - 1 && lengths[edge + 1] <= distance)
            {
                edge++;
            }
            var delta = polygon[(edge + 1) % polygon.Length] - polygon[edge];
            double length = lengths[edge + 1] - lengths[edge];
            points[i] = polygon[edge] + delta * (length == 0 ? 0 : (distance - lengths[edge]) / length);
        }
        return points;
    }

    private static double MeanSquaredDistance(Point[] source, Point[] target)
    {
        double sum = 0;
        foreach (var point in Resample(source))
        {
            double nearest = double.PositiveInfinity;
            for (int i = 0; i < target.Length; i++)
            {
                var ab = target[(i + 1) % target.Length] - target[i];
                var ap = point - target[i];
                double length = ab.LengthSquared;
                double t = length == 0 ? 0 : Math.Clamp(Vector.Multiply(ab, ap) / length, 0, 1);
                nearest = Math.Min(nearest, (ap - ab * t).LengthSquared);
            }
            sum += nearest;
        }
        return sum / CurveSamples;
    }

    private static int Crossings(Point[] polygon, double y, double[] xs)
    {
        int count = 0;
        Point a = polygon[^1];
        foreach (var b in polygon)
        {
            if ((a.Y > y) != (b.Y > y))
            {
                xs[count++] = a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
            }
            a = b;
        }
        Array.Sort(xs, 0, count);
        return count;
    }

    private static double IntersectionOverUnion(Point[] reference, Point[] prediction)
    {
        const int scale = 2;
        int top = (int)Math.Floor(scale * Math.Min(reference.Min(p => p.Y), prediction.Min(p => p.Y)));
        int bottom = (int)Math.Ceiling(scale * Math.Max(reference.Max(p => p.Y), prediction.Max(p => p.Y)));
        var a = new double[reference.Length];
        var b = new double[prediction.Length];
        long intersection = 0, area = 0;
        for (int y = top; y < bottom; y++)
        {
            int na = Crossings(reference, (y + 0.5) / scale, a);
            int nb = Crossings(prediction, (y + 0.5) / scale, b);
            for (int i = 0; i < na; i += 2)
            {
                area += Grid(a[i + 1]) - Grid(a[i]);
            }
            for (int j = 0; j < nb; j += 2)
            {
                area += Grid(b[j + 1]) - Grid(b[j]);
            }
            for (int i = 0, j = 0; i < na && j < nb;)
            {
                intersection += Math.Max(0, Math.Min(Grid(a[i + 1]), Grid(b[j + 1])) - Math.Max(Grid(a[i]), Grid(b[j])));
                if (a[i + 1] < b[j + 1])
                {
                    i += 2;
                }
                else
                {
                    j += 2;
                }
            }
        }
        return (double)intersection / (area - intersection);

        static int Grid(double x) => (int)Math.Ceiling(scale * x - 0.5);
    }

    private static Group Summarize(string name, IEnumerable<Score> scores)
    {
        var values = scores.ToArray();
        return new Group(name, values.Length, values.Average(x => x.IoU), Quantile(values.Select(x => x.IoU), 0.1),
            values.Average(x => x.Rms), Quantile(values.Select(x => x.Rms), 0.9));

        double Quantile(IEnumerable<double> data, double q) => data.Order().ElementAt((int)Math.Ceiling(q * values.Length) - 1);
    }

    private sealed record Sample(string Path, string Shape, int Width, int Height, Point[] Outline);
    private sealed record Score(string Image, string Shape, double IoU, double Rms);
    private sealed record Group(string Shape, int Count, double MeanIoU, double P10IoU, double MeanRms, double P90Rms);
    private sealed record Evaluation(string Name, Group[] Groups, Score[] Scores);
}
