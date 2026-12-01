using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.Json;

namespace FourierContour;

internal static class Program
{
    private static readonly ResourceManager Strings = new("FourierContour.ProgramStrings", typeof(Program).Assembly);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"] || args is ["train" or "predict", "--help" or "-h"])
        {
            Console.WriteLine(Text("Usage"));
            return 0;
        }

        try
        {
            switch (args[0])
            {
                case "train":
                    Train(ParseOptions(args, "--assets", "--validation", "--model", "--epochs", "--seed", "--max-side"));
                    break;
                case "predict":
                    Predict(ParseOptions(args, "--image", "--model", "--output"));
                    break;
                default:
                    throw new UsageException(Message("UnknownCommand", args[0]));
            }

            return 0;
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Text("Usage"));
            return 2;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(Text("Canceled"));
            return 130;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or NotSupportedException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static void Train(Dictionary<string, string> options)
    {
        var defaults = new TrainingSettings();
        int epochs = ReadInt(options, "--epochs", defaults.Epochs);
        if (epochs <= 0)
        {
            throw new UsageException(Text("PositiveEpochs"));
        }

        int maxSide = ReadInt(options, "--max-side", defaults.MaxInputSide);
        if (maxSide is < ContourModel.MinNetworkSide or > ContourModel.MaxNetworkSide)
        {
            throw new UsageException(Text("InvalidMaxSide"));
        }

        int seed = ReadInt(options, "--seed", defaults.Seed);
        string directory = FindProjectDirectory();
        string assets = Path.GetFullPath(options.GetValueOrDefault("--assets") ?? Path.Combine(directory, "Assets"));
        string modelPath = GetModelPath(options, directory);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancel;
        try
        {
            var report = ContourTrainer.Train(assets, modelPath,
                new TrainingSettings(Epochs: epochs, Seed: seed, MaxInputSide: maxSide,
                    ValidationDirectory: options.GetValueOrDefault("--validation")), cancellationToken: cancellation.Token);
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(Message("LossReport", Text("NormalizedBoundaryLoss")));
            Console.WriteLine(Message("ModelSaved", modelPath));
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static void Predict(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--image", out string? image))
        {
            throw new UsageException(Text("ImageRequired"));
        }

        string imagePath = Path.GetFullPath(image);
        string modelPath = GetModelPath(options, FindProjectDirectory());
        string? outputPath = options.TryGetValue("--output", out string? output) ? Path.GetFullPath(output) : null;
        if (outputPath is not null && (string.Equals(outputPath, imagePath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(outputPath, modelPath, StringComparison.OrdinalIgnoreCase)))
        {
            throw new UsageException(Text("OutputOverwritesInput"));
        }

        var model = ContourModel.Load(modelPath);
        float[] coefficients = model.PredictImage(imagePath);
        string formula = ContourData.FormatFormula(coefficients);
        if (outputPath is null)
        {
            Console.WriteLine(Message("Coefficients", JsonSerializer.Serialize(coefficients)));
            Console.WriteLine(formula);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? throw new UsageException(Text("OutputFileRequired")));
        File.WriteAllText(outputPath, JsonSerializer.Serialize(new { coefficients, formula }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(Message("PredictionSaved", outputPath));
    }

    private static Dictionary<string, string> ParseOptions(string[] args, params string[] allowed)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
        {
            string option = args[i];
            if (!allowed.Contains(option, StringComparer.Ordinal))
            {
                throw new UsageException(Message("UnknownOption", option));
            }

            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new UsageException(Message("MissingValue", option));
            }

            if (!options.TryAdd(option, args[i + 1]))
            {
                throw new UsageException(Message("DuplicateOption", option));
            }
        }

        return options;
    }

    private static int ReadInt(Dictionary<string, string> options, string option, int fallback) =>
        !options.TryGetValue(option, out string? value) ? fallback :
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number :
        throw new UsageException(Message("InvalidInteger", option));

    private static string GetModelPath(Dictionary<string, string> options, string directory) =>
        Path.GetFullPath(options.GetValueOrDefault("--model") ?? Path.Combine(directory, "artifacts", "contour-model.bin"));

    private static string FindProjectDirectory()
    {
        // ArtifactsOutput can put the executable outside the FourierContour source subtree.
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string root = directory.FullName;
                if (File.Exists(Path.Combine(root, "FourierNet", "FourierNet.csproj")))
                {
                    return root;
                }

                string source = Path.Combine(root, "Code", "MathTest", "FourierContour");
                if (File.Exists(Path.Combine(source, "FourierNet", "FourierNet.csproj")))
                {
                    return source;
                }
            }
        }

        return AppContext.BaseDirectory;
    }

    private static string Text(string key) => Strings.GetString(key) ?? throw new MissingManifestResourceException(key);

    private static string Message(string key, string value) => string.Format(CultureInfo.CurrentCulture, Text(key), value);

    private sealed class UsageException(string message) : Exception(message)
    {
    }
}
