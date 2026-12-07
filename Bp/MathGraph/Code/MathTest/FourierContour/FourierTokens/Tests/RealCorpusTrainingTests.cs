using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace FourierTokens;

public sealed class RealCorpusTrainingTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Reports = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TokenTrainingOptions Budget = new(Epochs: 24, HiddenSize: 32, Layers: 1, Seed: 42);

    [Fact]
    [Trait("TestCategory", "RealCorpus")]
    public void AuditsFullAndMiniThenTrainsOnIndependentSplits()
    {
        string project = Path.GetFullPath(typeof(RealCorpusTrainingTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierTokensProjectDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierTokens project directory metadata."));
        string root = FindRepository(project);
        string tokenizerDirectory = Path.Combine(root, "minimind_model");
        var tokenizer = new CorpusTokenizer(tokenizerDirectory);
        string archive = Path.Combine(project, "artifacts", "real-run");
        string runId = Guid.NewGuid().ToString("N");
        string run = Path.Combine(archive, runId);
        output.WriteLine(run);
        // The workspace may contain a junction; production manifests require ordinary directories.
        string staging = Directory.CreateTempSubdirectory("FourierTokens-RealCorpus-").FullName;
        (string MiniReport, string FullSourceSha256, string MiniSourceSha256) result;
        try
        {
            result = RunCorpora();
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                string destination = Archived(file);
                Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidOperationException("Missing archive directory."));
                File.Copy(file, destination);
            }
            Directory.Delete(staging, recursive: true);
        }

        string pointer = Path.Combine(archive, $"latest-{runId}.tmp");
        Save(pointer, new
        {
            RunId = runId,
            FullReport = $"{runId}/full/result.json",
            MiniReport = $"{runId}/mini/{result.MiniReport}",
            result.FullSourceSha256,
            result.MiniSourceSha256
        });
        File.Move(pointer, Path.Combine(archive, "latest.json"), overwrite: true);

        (string MiniReport, string FullSourceSha256, string MiniSourceSha256) RunCorpora()
        {
            Save(Path.Combine(staging, "settings.json"), new { Budget, tokenizer.Identity, tokenizer.VocabularySize });

            var full = Prepare("full", "sft_t2t.jsonl");
            var mini = Prepare("mini", "sft_t2t_mini.jsonl");
            var fullTurns = ReadSourceTurns(full.Manifest).ToHashSet();
            var miniTurns = ReadSourceTurns(mini.Manifest).ToHashSet();
            var fullPairs = ReadPairs(full.Manifest).Select(DatasetSplit.GetKey).ToHashSet();
            var miniPairs = ReadPairs(mini.Manifest).Select(DatasetSplit.GetKey).ToHashSet();
            Save(Path.Combine(staging, "overlap.json"), new
            {
                FullUniqueSourceTurns = fullTurns.Count, MiniUniqueSourceTurns = miniTurns.Count,
                SharedSourceTurns = miniTurns.Count(fullTurns.Contains),
                FullUniquePairs = fullPairs.Count, MiniUniquePairs = miniPairs.Count,
                SharedExactPairs = miniPairs.Count(fullPairs.Contains),
                CombinedUniquePairs = fullPairs.Count + miniPairs.Count(pair => !fullPairs.Contains(pair))
            });

            TrainAndEvaluate(full.Directory, full.Manifest, full.Statistics.Written, allowInsufficientGroups: false);
            string miniReport = TrainAndEvaluate(mini.Directory, mini.Manifest, mini.Statistics.Written, allowInsufficientGroups: true);
            return (miniReport, full.Statistics.SourceSha256, mini.Statistics.SourceSha256);
        }

        (string Directory, string Manifest, SftContourStatistics Statistics) Prepare(string name, string file)
        {
            string directory = Path.Combine(staging, name);
            string manifest = Path.Combine(directory, "pairs.jsonl");
            string source = Path.Combine(root, "minimind_dataset", file);
            var stats = SftContourExtractor.Extract(source, manifest, tokenizer, Budget.MaxLength);
            Save(Path.Combine(directory, "prepare.json"), new { Statistics = stats with { OutputPath = Archived(manifest) }, ManifestSha256 = Hash(manifest) });
            output.WriteLine($"{name}: {stats.LinesRead} lines, {stats.BytesRead} bytes, {stats.Written} pairs, SHA-256 {stats.SourceSha256}");
            Assert.Equal(new FileInfo(source).Length, stats.BytesRead);
            return (directory, manifest, stats);
        }

        string Archived(string path) => Path.Combine(run, Path.GetRelativePath(staging, path));

        IEnumerable<PairSample> ReadPairs(string manifest) => PairData.Read(manifest, tokenizer.VocabularySize, Budget.MaxLength);

        string TrainAndEvaluate(string directory, string manifest, long written, bool allowInsufficientGroups)
        {
            string splits = Path.Combine(directory, "split");
            string[] paths = [Path.Combine(splits, "train.jsonl"), Path.Combine(splits, "validation.jsonl"), Path.Combine(splits, "test.jsonl")];
            DatasetSplitStatistics? split = null;
            string stage = "split";
            try
            {
                try
                {
                    DatasetSplit.Split(manifest, splits, Budget.Seed, out split);
                }
                catch (InvalidDataException ex) when (allowInsufficientGroups && split is { IndependentGroups: < 3 })
                {
                    Assert.Contains("at least three independent groups are required after deduplication", ex.Message);
                    Assert.All(paths, path => Assert.False(File.Exists(path)));
                    Assert.False(File.Exists(Path.Combine(directory, "training", "model.bin")));
                    if (written == 0)
                    {
                        Assert.Equal(0, split.IndependentGroups);
                        Assert.Equal(0, split.UniquePairs);
                    }
                    string reason = written == 0 ? "no eligible pairs" : "insufficient independent groups";
                    Save(Path.Combine(directory, "audit.json"), new { Status = "not trained", Reason = reason, Rejection = ex.Message, Split = split });
                    output.WriteLine($"{Path.GetFileName(directory)}: {reason}; {split.IndependentGroups} independent groups");
                    return "audit.json";
                }

                Assert.True(written > 0);
                Assert.NotNull(split);
                Assert.Equal(split.IndependentGroups, split.GroupsBySplit.Sum());
                Assert.Equal(split.UniquePairs, split.SamplesBySplit.Sum());
                Save(Path.Combine(directory, "split.json"), new { Status = "complete", Statistics = split, Files = paths.Select(path => new { Path = Archived(path), Sha256 = Hash(path) }) });

                stage = "train";
                var trained = TokenTraining.Train(paths[0], paths[1], Path.Combine(directory, "training"), tokenizer.Identity,
                    tokenizer.VocabularySize, Budget, resume: false, default);
                Assert.Equal(Budget.Epochs, trained.CompletedEpochs);
                Assert.Equal(split.SamplesBySplit[0], trained.TrainSamples);
                Assert.Equal(split.SamplesBySplit[1], trained.ValidationSamples);
                Assert.Equal(trained.History.OrderBy(epoch => epoch.ValidationLoss).First().Epoch, trained.BestEpoch);
                Assert.True(File.Exists(trained.ModelPath));
                Assert.True(File.Exists(trained.CheckpointPath));

                stage = "evaluate";
                var metrics = TokenTraining.Evaluate(paths[2], trained.ModelPath, tokenizer.Identity, default);
                Save(Path.Combine(directory, "evaluate.json"), metrics);
                Assert.Equal(split.SamplesBySplit[2], metrics.Samples);
                Assert.All(new[] { metrics.Loss, metrics.BaselineLoss, metrics.BoundaryRms, metrics.BaselineBoundaryRms },
                    metric => Assert.True(double.IsFinite(metric)));

                stage = "predict";
                var heldOut = ReadPairs(paths[2]).First();
                string prediction = Path.Combine(directory, "prediction.json");
                string tokens = JsonSerializer.Serialize(heldOut.TokenIds);
                Assert.Equal(0, Program.Main(["predict", "--model", trained.ModelPath, "--tokenizer", tokenizerDirectory,
                    "--tokens", tokens, "--out", prediction]));
                using var result = JsonDocument.Parse(File.ReadAllBytes(prediction));
                Assert.Equal(heldOut.Coefficients.Length, result.RootElement.GetProperty("coefficients").GetArrayLength());
                Assert.Equal(JsonValueKind.Object, heldOut.Source.ValueKind);
                var archivedTraining = trained with
                {
                    ModelPath = Archived(trained.ModelPath),
                    CheckpointPath = Archived(trained.CheckpointPath),
                    MetricsPath = Archived(trained.MetricsPath)
                };
                Save(Path.Combine(directory, "result.json"), new { Budget, Split = split, Training = archivedTraining, Evaluation = metrics, Prediction = Archived(prediction), PredictionSampleId = heldOut.Id, PredictionSource = heldOut.Source });
                output.WriteLine($"{Path.GetFileName(directory)}: selected epoch {trained.BestEpoch}; test loss {metrics.Loss:R} (baseline {metrics.BaselineLoss:R}), RMS {metrics.BoundaryRms:R} (baseline {metrics.BaselineBoundaryRms:R})");
                return "result.json";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or Xunit.Sdk.XunitException)
            {
                Save(Path.Combine(directory, "failure.json"), new { Stage = stage, Error = ex.Message, Split = split });
                throw;
            }
        }
    }

    private static string FindRepository(string project)
    {
        for (DirectoryInfo? directory = new(project); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "minimind_dataset")) &&
                File.Exists(Path.Combine(directory.FullName, "minimind_model", "tokenizer.json")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Cannot find the repository with minimind_dataset and minimind_model.");
    }

    private static IEnumerable<(string Hash, int AssistantTurn)> ReadSourceTurns(string manifest)
    {
        foreach (string row in File.ReadLines(manifest))
        {
            using var json = JsonDocument.Parse(row);
            var source = json.RootElement.GetProperty("source");
            yield return (source.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Missing source record hash."),
                source.GetProperty("assistantTurn").GetInt32());
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void Save<T>(string path, T report) => File.WriteAllText(path, JsonSerializer.Serialize(report, Reports));
}
