#if FOURIER_TOKENS_CLI
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text;
using System.Text.Json;
using FourierContour;

namespace FourierTokens;

internal static class Program
{
    private static readonly ResourceManager Strings = new("FourierTokens.ProgramStrings", typeof(Program).Assembly);
    private static readonly JsonSerializerOptions ReportOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly TokenTrainingOptions Defaults = new();

    [STAThread]
    internal static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancel;
        try
        {
            if (args is [] or ["help" or "--help" or "-h"] ||
                args is ["prepare" or "split" or "train" or "evaluate" or "predict", "--help" or "-h"])
            {
                Console.WriteLine(Text("Usage"));
                return 0;
            }

            CancellationToken ct = cancellation.Token;
            switch (args[0])
            {
                case "prepare":
                    Prepare(Parse(args, "--source", "--tokenizer", "--out", "--max-length"), ct);
                    break;
                case "split":
                    Split(Parse(args, "--data", "--out", "--seed"), ct);
                    break;
                case "train":
                    Train(Parse(args, "--train", "--validation", "--out", "--tokenizer", "--epochs", "--hidden",
                        "--layers", "--batch", "--seed", "--lr", "--max-length", "--resume"), ct);
                    break;
                case "evaluate":
                    Evaluate(Parse(args, "--test", "--model", "--tokenizer"), ct);
                    break;
                case "predict":
                    Predict(Parse(args, "--model", "--tokenizer", "--text", "--tokens", "--out"), ct);
                    break;
                default:
                    throw new UsageException(Text("UnknownCommand", args[0]));
            }

            return 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.Error.WriteLine(Text("Canceled"));
            return 130;
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Text("HelpHint"));
            return 2;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or JsonException or FormatException or OverflowException or InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine(Text("Failed", ex.Message));
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static void Prepare(Dictionary<string, string> options, CancellationToken ct)
    {
        string source = Required(options, "--source");
        string directory = Required(options, "--tokenizer");
        string output = Required(options, "--out");
        int maxLength = ReadInt(options, "--max-length", Defaults.MaxLength, minimum: 1);
        ProtectInputs([output], [source, .. TokenizerFiles(directory)]);
        ct.ThrowIfCancellationRequested();
        var tokenizer = new CorpusTokenizer(directory);
        WriteReport(SftContourExtractor.Extract(source, output, tokenizer, maxLength, ct), ct);
    }

    private static void Split(Dictionary<string, string> options, CancellationToken ct)
    {
        string data = Required(options, "--data");
        string output = Required(options, "--out");
        int seed = ReadInt(options, "--seed");
        ProtectInputs([Path.Combine(output, "train.jsonl"), Path.Combine(output, "validation.jsonl"), Path.Combine(output, "test.jsonl")], [data]);
        ct.ThrowIfCancellationRequested();
        // The splitter writes in place; deny writes through other names for the same input file.
        using var input = File.OpenRead(data);
        DatasetSplit.Split(data, output, seed);
        ct.ThrowIfCancellationRequested();
        Console.WriteLine(Text("SplitComplete", output));
    }

    private static void Train(Dictionary<string, string> args, CancellationToken ct)
    {
        string train = Required(args, "--train");
        string validation = Required(args, "--validation");
        string output = Required(args, "--out");
        string directory = Required(args, "--tokenizer");
        var options = new TokenTrainingOptions(
            Epochs: ReadInt(args, "--epochs", Defaults.Epochs, minimum: 1),
            HiddenSize: ReadInt(args, "--hidden", Defaults.HiddenSize, minimum: 16, maximum: 256),
            Layers: ReadInt(args, "--layers", Defaults.Layers, minimum: 1, maximum: 8),
            BatchSize: ReadInt(args, "--batch", Defaults.BatchSize, minimum: 1),
            Seed: ReadInt(args, "--seed", Defaults.Seed),
            LearningRate: ReadLearningRate(args),
            MaxLength: ReadInt(args, "--max-length", Defaults.MaxLength, minimum: 1, maximum: TokenContourModel.MaxSupportedLength));
        if (options.HiddenSize % 16 != 0)
        {
            throw new UsageException(Text("HiddenMultiple"));
        }

        ProtectInputs([Path.Combine(output, "model.bin"), Path.Combine(output, "last.checkpoint"), Path.Combine(output, "metrics.json")],
            [train, validation, .. TokenizerFiles(directory)]);
        ct.ThrowIfCancellationRequested();
        var tokenizer = new CorpusTokenizer(directory);
        WriteReport(TokenTraining.Train(train, validation, output, tokenizer.Identity, tokenizer.VocabularySize, options,
            args.ContainsKey("--resume"), ct), ct);
    }

    private static void Evaluate(Dictionary<string, string> options, CancellationToken ct)
    {
        string test = Required(options, "--test");
        string model = Required(options, "--model");
        string directory = Required(options, "--tokenizer");
        ct.ThrowIfCancellationRequested();
        var tokenizer = new CorpusTokenizer(directory);
        WriteReport(TokenTraining.Evaluate(test, model, tokenizer.Identity, ct), ct);
    }

    private static void Predict(Dictionary<string, string> options, CancellationToken ct)
    {
        string modelPath = Required(options, "--model");
        string directory = Required(options, "--tokenizer");
        string? output = options.GetValueOrDefault("--out");
        string? text = options.GetValueOrDefault("--text");
        string? tokens = options.GetValueOrDefault("--tokens");
        if ((text is null) == (tokens is null))
        {
            throw new UsageException(Text("PredictionInput"));
        }

        if (output is not null)
        {
            output = Path.GetFullPath(output);
            ProtectInputs([output], [modelPath, .. TokenizerFiles(directory)]);
        }

        int[]? explicitIds = tokens is null ? null : ReadTokens(tokens);
        ct.ThrowIfCancellationRequested();
        var tokenizer = new CorpusTokenizer(directory);
        var model = TokenContourModel.Load(modelPath, tokenizer.Identity);
        int[] tokenIds = explicitIds ?? tokenizer.Encode(text!);
        if (tokenIds.Length == 0 || tokenIds.Length > model.MaxLength ||
            Array.Exists(tokenIds, id => id < 0 || id >= Math.Min(model.VocabularySize, tokenizer.VocabularySize)))
        {
            throw new UsageException(Text("TokenRange", model.MaxLength, Math.Min(model.VocabularySize, tokenizer.VocabularySize) - 1));
        }

        ct.ThrowIfCancellationRequested();
        float[] coefficients = model.Predict(tokenIds);
        string formula = ContourData.FormatFormula(coefficients);
        string json = JsonSerializer.Serialize(new { coefficients, formula });
        ct.ThrowIfCancellationRequested();
        if (output is null)
        {
            Console.WriteLine(json);
            return;
        }

        string parent = Path.GetDirectoryName(output) ?? throw new UsageException(Text("OutputFileRequired"));
        Directory.CreateDirectory(parent);
        string temporary = Path.Combine(parent, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
            }

            ct.ThrowIfCancellationRequested();
            File.Move(temporary, output, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static Dictionary<string, string> Parse(string[] args, params string[] allowed)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            string option = args[i];
            if (!allowed.Contains(option, StringComparer.Ordinal))
            {
                throw new UsageException(Text("UnknownOption", option));
            }

            string value = string.Empty;
            if (option != "--resume")
            {
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new UsageException(Text("MissingValue", option));
                }

                value = args[i];
            }

            if (!options.TryAdd(option, value))
            {
                throw new UsageException(Text("DuplicateOption", option));
            }
        }

        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) ? value : throw new UsageException(Text("RequiredOption", name));

    private static int ReadInt(Dictionary<string, string> options, string name, int? fallback = null,
        int minimum = int.MinValue, int maximum = int.MaxValue)
    {
        if (fallback is int defaultValue && !options.ContainsKey(name))
        {
            return defaultValue;
        }

        return int.TryParse(Required(options, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
            value >= minimum && value <= maximum
            ? value : throw new UsageException(Text("IntegerRange", name, minimum, maximum));
    }

    private static float ReadLearningRate(Dictionary<string, string> options) =>
        !options.TryGetValue("--lr", out string? text) ? Defaults.LearningRate :
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) && value is > 0 and <= 1
            ? value : throw new UsageException(Text("LearningRateRange"));

    private static int[] ReadTokens(string json)
    {
        try
        {
            int[]? ids = JsonSerializer.Deserialize<int[]>(json);
            return ids is { Length: > 0 } ? ids : throw new UsageException(Text("InvalidTokens"));
        }
        catch (JsonException ex)
        {
            throw new UsageException(Text("InvalidTokens"), ex);
        }
    }

    private static string[] TokenizerFiles(string directory) =>
        [Path.Combine(directory, "tokenizer.json"), Path.Combine(directory, "tokenizer_config.json")];

    private static void ProtectInputs(string[] outputs, string[] inputs)
    {
        var paths = new HashSet<string>(inputs.Select(ResolvePath), StringComparer.OrdinalIgnoreCase);
        foreach (string output in outputs)
        {
            if (paths.Contains(ResolvePath(output)))
            {
                throw new UsageException(Text("OutputOverwritesInput", output));
            }
        }
    }

    private static string ResolvePath(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return ResolveLinks(new FileInfo(path));
    }

    private static string ResolveLinks(FileSystemInfo entry)
    {
        string? parent = Path.GetDirectoryName(entry.FullName);
        if (parent is null)
        {
            return entry.FullName;
        }

        try
        {
            if (entry.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                return target.FullName;
            }
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // New output entries can still have an existing linked ancestor.
        }

        return Path.Combine(ResolveLinks(new DirectoryInfo(parent)), entry.Name);
    }

    private static void WriteReport<T>(T report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Console.WriteLine(JsonSerializer.Serialize(report, ReportOptions));
    }

    private static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Strings.GetString(key) ?? key, args);

    private sealed class UsageException(string message, Exception? innerException = null) : Exception(message, innerException);
}
#endif
