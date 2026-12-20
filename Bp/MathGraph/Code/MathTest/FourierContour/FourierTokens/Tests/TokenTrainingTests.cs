using System.IO;
using Xunit;

namespace FourierTokens;

public sealed class TokenTrainingTests
{
    private const string Identity = "test-vocabulary";
    private readonly string _directory = Directory.CreateTempSubdirectory("FourierTokens-").FullName;
    private readonly TokenTrainingOptions _options = new(Epochs: 2, HiddenSize: 16, BatchSize: 2, MaxLength: 16);

    [Fact]
    public void ResumeProducesTheSameCheckpointAsUninterruptedTraining()
    {
        string train = Write("train", Sample("a", [1, 2], 0.2f), Sample("b", [2, 1], 0.6f), Sample("c", [2], 0.4f));
        string validation = Write("val", Sample("v", [3], 0.5f));
        var expected = Train(train, validation, "full", _options);
        var first = Train(train, validation, "resume", _options with { Epochs = 1 });

        var actual = Train(train, validation, "resume", _options, resume: true);

        Assert.Equal(File.ReadAllBytes(expected.CheckpointPath), File.ReadAllBytes(actual.CheckpointPath));
        Assert.Equal(File.ReadAllBytes(expected.ModelPath), File.ReadAllBytes(actual.ModelPath));
        Assert.NotEqual(first.History[0].TrainLoss, actual.History[1].TrainLoss);
        Assert.Equal(actual.History.MinBy(epoch => epoch.ValidationLoss)?.Epoch, actual.BestEpoch);
    }

    [Fact]
    public void ResumeAtSameEpochRestoresPublishedArtifactsFromCheckpoint()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("val", Sample("v", [2], 0.5f));
        var initial = Train(train, validation, "output", _options);
        byte[] model = File.ReadAllBytes(initial.ModelPath);
        byte[] metrics = File.ReadAllBytes(initial.MetricsPath);
        File.Delete(initial.ModelPath);
        File.Delete(initial.MetricsPath);

        var resumed = Train(train, validation, "output", _options, resume: true);

        Assert.Equal(model, File.ReadAllBytes(resumed.ModelPath));
        Assert.Equal(metrics, File.ReadAllBytes(resumed.MetricsPath));
    }

    [Fact]
    public void EvaluatesBoundaryAgainstMeanOfTrainingLabelsOnly()
    {
        string train = Write("train", Sample("a", [1], 0.2f), Sample("b", [2], 0.6f));
        string validation = Write("val", Sample("v", [3], 0.9f));
        string test = Write("test", Sample("t", [4], 0.4f));
        var trained = Train(train, validation, "output", _options with { Epochs = 1 });

        var result = TokenTraining.Evaluate(test, trained.ModelPath, Identity, default);

        Assert.Equal(0, result.BaselineBoundaryRms, 6);
        Assert.Equal(0, result.BaselineLoss, 6);
        Assert.True(double.IsFinite(result.Loss));
        Assert.True(double.IsFinite(result.BoundaryRms));
    }

    [Fact]
    public void ChangedTrainingDataCannotReplaceAnExistingCheckpoint()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("val", Sample("v", [2], 0.5f));
        var initial = Train(train, validation, "output", _options with { Epochs = 1 });
        byte[] before = File.ReadAllBytes(initial.CheckpointPath);
        Write("train", Sample("a", [1], 0.3f));

        Assert.Throws<InvalidDataException>(() => Train(train, validation, "output", _options, resume: true));
        Assert.Equal(before, File.ReadAllBytes(initial.CheckpointPath));
    }

    [Fact]
    public void OverlappingGroupCannotBeUsedAsIndependentTestData()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("val", Sample("v", [2], 0.5f));
        var initial = Train(train, validation, "output", _options with { Epochs = 1 });
        string test = Write("test", Sample("v", [3], 0.8f));

        Assert.Throws<InvalidDataException>(() => TokenTraining.Evaluate(test, initial.ModelPath, Identity, default));
    }

    [Theory]
    [InlineData("groupId")]
    [InlineData("id")]
    [InlineData("tokenIds")]
    [InlineData("coefficients")]
    public void TrainRejectsEachIndependentValidationOverlap(string field)
    {
        var source = Sample("a", [1, 2], 0.2f);
        string train = Write("train", source);
        string validation = Write("validation", Overlap(source, field));

        var error = Assert.Throws<InvalidDataException>(() => Train(train, validation, "output", _options));

        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData("groupId", false)]
    [InlineData("id", false)]
    [InlineData("tokenIds", false)]
    [InlineData("coefficients", false)]
    [InlineData("groupId", true)]
    [InlineData("id", true)]
    [InlineData("tokenIds", true)]
    [InlineData("coefficients", true)]
    public void ReloadedModelRejectsTestOverlapWithEitherSplit(string field, bool withValidation)
    {
        var a = Sample("a", [1, 2], 0.2f);
        var b = Sample("b", [2, 1], 0.5f);
        var trained = Train(Write("train", a), Write("validation", b), "output", _options with { Epochs = 1 });
        string test = Write("test", Overlap(withValidation ? b : a, field));

        var error = Assert.Throws<InvalidDataException>(() => TokenTraining.Evaluate(test, trained.ModelPath, Identity, default));

        Assert.Contains(field, error.Message);
    }

    [Theory]
    [InlineData("train")]
    [InlineData("validation")]
    [InlineData("test")]
    public void RejectsConflictingIdWithinEachManifest(string split)
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("validation", Sample("b", [2], 0.5f));
        string conflicting = Write(split, Sample("c", [3], 0.6f), Sample("c", [4], 0.7f));
        Action run = split == "test"
            ? () => TokenTraining.Evaluate(conflicting, Train(train, validation, "output", _options).ModelPath, Identity, default)
            : () => Train(train, validation, "output", _options);

        var error = Assert.Throws<InvalidDataException>(run);

        Assert.Contains("id", error.Message);
    }

    [Fact]
    public void RejectsOversizedEmbeddedModelWithMatchingFileLength()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("validation", Sample("b", [2], 0.5f));
        var trained = Train(train, validation, "output", _options with { Epochs = 1 });
        using (var stream = File.Open(trained.CheckpointPath, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = 5 * sizeof(int) + 3 * 32;
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            _ = TokenContourModel.ReadParameters(reader, trainingState: true);
            stream.Position += 2 * sizeof(int) + 3 * sizeof(double);
            using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            int length = TokenContourModel.MaxInferenceBytes + 1;
            writer.Write(length);
            stream.SetLength(stream.Position + length);
        }

        var error = Assert.Throws<InvalidDataException>(() => Train(train, validation, "output", _options, resume: true));

        Assert.Contains("最佳模型", error.Message);
    }

    [Fact]
    public void ResumeRejectsEmbeddedExclusionsThatDifferFromTheManifests()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("validation", Sample("b", [2], 0.5f));
        var trained = Train(train, validation, "output", _options with { Epochs = 1 });
        using (var stream = File.Open(trained.CheckpointPath, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Seek(-1, SeekOrigin.End);
            int original = stream.ReadByte();
            stream.Seek(-1, SeekOrigin.End);
            stream.WriteByte((byte)(original ^ 1));
        }

        var error = Assert.Throws<InvalidDataException>(() => Train(train, validation, "output", _options, resume: true));

        Assert.Contains("排除指纹", error.Message);
    }

    [Fact]
    public void InitialPredictionStartsNearTrainingMean()
    {
        float[] mean = Sample("a", [1], 0.6f).Coefficients;
        var model = TokenContourModel.Create(8, _options, mean);

        float[] prediction = model.Predict([1]);

        Assert.InRange(prediction.Zip(mean, (predictionValue, meanValue) => MathF.Abs(predictionValue - meanValue)).Max(), 0, 0.005f);
    }

    private static PairSample Overlap(PairSample original, string field)
    {
        var independent = Sample("external", [5, 6], 0.8f);
        return field switch
        {
            "groupId" => independent with { GroupId = original.GroupId },
            "id" => independent with { Id = original.Id },
            "tokenIds" => independent with { TokenIds = original.TokenIds },
            "coefficients" => independent with { Coefficients = original.Coefficients },
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }

    [Fact]
    public void LoadingRejectsAnotherTokenizer()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("val", Sample("v", [2], 0.5f));
        var initial = Train(train, validation, "output", _options with { Epochs = 1 });

        Assert.Throws<InvalidDataException>(() => TokenContourModel.Load(initial.ModelPath, "another-vocabulary"));
    }

    [Fact]
    public void CancellationPreservesThePublishedModel()
    {
        string train = Write("train", Sample("a", [1], 0.2f));
        string validation = Write("val", Sample("v", [2], 0.5f));
        var initial = Train(train, validation, "output", _options with { Epochs = 1 });
        byte[] before = File.ReadAllBytes(initial.ModelPath);

        Assert.Throws<OperationCanceledException>(() => TokenTraining.Train(train, validation,
            Path.Combine(_directory, "output"), Identity, 8, _options, true, new CancellationToken(true)));
        Assert.Equal(before, File.ReadAllBytes(initial.ModelPath));
    }

    private TokenTrainingResult Train(string train, string validation, string output, TokenTrainingOptions options, bool resume = false) =>
        TokenTraining.Train(train, validation, Path.Combine(_directory, output), Identity, 8, options, resume, default);

    private string Write(string name, params PairSample[] samples)
    {
        string path = Path.Combine(_directory, name + ".jsonl");
        using var writer = File.CreateText(path);
        foreach (var sample in samples)
        {
            PairData.WriteLine(writer, sample);
        }

        return path;
    }

    private static PairSample Sample(string id, int[] tokens, float center)
    {
        var coefficients = new float[TokenContourModel.CoefficientCount];
        coefficients[0] = center;
        coefficients[1] = 0.5f;
        coefficients[2] = 0.1f;
        coefficients[5] = 0.1f;
        return new PairSample(id, id, tokens, coefficients);
    }
}
