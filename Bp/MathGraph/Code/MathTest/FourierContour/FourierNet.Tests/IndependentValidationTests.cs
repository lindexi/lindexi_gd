using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class IndependentValidationTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void IndependentDirectoryKeepsAllDistinctTrainingImages()
    {
        var (training, validation, modelPath) = CreateDirectories();
        CopyAsset("1.png", training, "training-1.png");
        CopyAsset("2.png", training, "training-2.png");
        CopyAsset("1.png", training, "copy-of-training-1.png");
        CopyAsset("a.png", validation, "validation.png");

        var report = ContourTrainer.Train(training, modelPath, new TrainingSettings(Epochs: 1, ValidationDirectory: validation));

        Assert.AreEqual((2, 1, true), (report.TrainingImages, report.ValidationImages, report.UsesIndependentValidation));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void RenamedCopiesDoNotAffectIndependentValidationOrCheckpoint()
    {
        var (training, validation, modelPath) = CreateDirectories();
        CopyAsset("1.png", training, "training.png");
        CopyAsset("2.png", validation, "validation.png");
        var settings = new TrainingSettings(Epochs: 2, ValidationDirectory: validation);
        var expected = ContourTrainer.Train(training, modelPath, settings);
        byte[] expectedModel = File.ReadAllBytes(modelPath);
        CopyAsset("1.png", validation, "overlap.png");
        CopyAsset("2.png", validation, "duplicate.png");

        var actual = ContourTrainer.Train(training, modelPath, settings);

        Assert.AreEqual((expected, Convert.ToHexString(expectedModel)), (actual, Convert.ToHexString(File.ReadAllBytes(modelPath))));
    }

    [STATestMethod]
    [TestCategory("Training")]
    [DataRow(false)]
    [DataRow(true)]
    public void RejectsIndependentValidationWithoutDistinctImages(bool includeTrainingCopy)
    {
        var (training, validation, _) = CreateDirectories();
        CopyAsset("1.png", training, "training.png");
        if (includeTrainingCopy)
        {
            CopyAsset("1.png", validation, "overlap.png");
        }

        Assert.ThrowsException<InvalidDataException>(() => TrainingSession.Create(training,
            new TrainingSettings(ValidationDirectory: validation)));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void RejectsEmptyTrainingDirectoryEvenWithIndependentValidationImages()
    {
        var (training, validation, _) = CreateDirectories();
        CopyAsset("2.png", validation, "validation.png");

        Assert.ThrowsException<InvalidDataException>(() => TrainingSession.Create(training,
            new TrainingSettings(ValidationDirectory: validation)));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void RejectsValidationDirectoryThatResolvesToTrainingDirectory()
    {
        var (training, _, _) = CreateDirectories();
        CopyAsset("1.png", training, "training.png");

        Assert.ThrowsException<ArgumentException>(() => TrainingSession.Create(training,
            new TrainingSettings(ValidationDirectory: Path.Combine(training, "."))));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void ResumedTrainingCannotOverwriteEvenAnExcludedValidationCopy()
    {
        var (training, validation, _) = CreateDirectories();
        CopyAsset("1.png", training, "training.png");
        CopyAsset("2.png", validation, "validation.png");
        string overlap = CopyAsset("1.png", validation, "overlap.png");
        var session = TrainingSession.Create(training, new TrainingSettings(ValidationDirectory: validation));

        Assert.ThrowsException<ArgumentException>(() => session.TrainMore(overlap, 1, 8, 0.0015f));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void AutomaticHoldoutDoesNotClaimIndependentValidation()
    {
        var (training, _, modelPath) = CreateDirectories();
        CopyAsset("1.png", training, "training-1.png");
        CopyAsset("2.png", training, "training-2.png");

        var report = ContourTrainer.Train(training, modelPath, new TrainingSettings(Epochs: 1));

        Assert.AreEqual((1, 1, false), (report.TrainingImages, report.ValidationImages, report.UsesIndependentValidation));
    }

    private (string Training, string Validation, string ModelPath) CreateDirectories()
    {
        string root = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"validation-{Guid.NewGuid():N}");
        TestContext.WriteLine(root);
        string training = Directory.CreateDirectory(Path.Combine(root, "train")).FullName;
        string validation = Directory.CreateDirectory(Path.Combine(root, "validation")).FullName;
        return (training, validation, Path.Combine(root, "model.bin"));
    }

    private static string CopyAsset(string asset, string directory, string name)
    {
        string root = typeof(IndependentValidationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        string path = Path.Combine(directory, name);
        File.Copy(Path.Combine(root, "Assets", asset), path);
        return path;
    }
}
