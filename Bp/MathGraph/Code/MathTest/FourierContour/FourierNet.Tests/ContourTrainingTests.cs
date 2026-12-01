using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class ContourTrainingTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void FullTrainingSavesModelThatCanBeReloadedForInference()
    {
        string root = typeof(ContourTrainingTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        string assets = Path.Combine(root, "Assets");
        string modelPath = Path.Combine(root, "artifacts", "contour-model.bin");
        TestContext.WriteLine($"Training assets: {assets}");
        TestContext.WriteLine($"Model path: {modelPath}");

        var settings = new TrainingSettings();
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        var report = ContourTrainer.Train(assets, modelPath, settings, cancellationToken: cancellationToken);

        TestContext.WriteLine(report.ToString());
        Assert.IsTrue(report.TrainingImages > 0 && report.ValidationImages > 0, "Expected nonempty training and validation splits.");
        Assert.IsTrue(double.IsFinite(report.TrainingLoss) && report.TrainingLoss >= 0, "Expected finite nonnegative training loss.");
        Assert.IsTrue(double.IsFinite(report.InitialTrainingLoss) && report.TrainingLoss < report.InitialTrainingLoss,
            "Expected the saved model to improve training loss over the initial model.");
        Assert.IsTrue(double.IsFinite(report.InitialLoss) && report.InitialLoss >= 0, "Expected finite nonnegative initial validation loss.");
        Assert.IsTrue(double.IsFinite(report.ValidationLoss) && report.ValidationLoss >= 0, "Expected finite nonnegative validation loss.");

        string checkpointPath = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"contour-first-epoch-{Guid.NewGuid():N}.bin");
        var firstEpoch = ContourTrainer.Train(assets, checkpointPath, settings with { Epochs = 1 }, cancellationToken: cancellationToken);
        Assert.IsTrue(report.ValidationLoss <= firstEpoch.ValidationLoss,
            "Expected the selected checkpoint to be at least as good on validation as the first epoch.");
        Assert.IsTrue(File.Exists(modelPath), $"Training did not persist a model at {modelPath}.");

        string image = Directory.EnumerateFiles(assets, "*.png").Order(StringComparer.Ordinal).First();
        var model = ContourModel.Load(modelPath);
        float[] prediction = model.PredictImage(image);
        Assert.AreEqual(2 + 4 * ContourData.Order, prediction.Length);
        Assert.IsTrue(Array.TrueForAll(prediction, float.IsFinite), "Expected finite coefficients after loading the trained model.");

        string roundTripPath = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"contour-roundtrip-{Guid.NewGuid():N}.bin");
        TestContext.WriteLine($"Round-trip model path: {roundTripPath}");
        model.Save(roundTripPath);
        float[] reloadedPrediction = ContourModel.Load(roundTripPath).PredictImage(image);
        CollectionAssert.AreEqual(prediction, reloadedPrediction);
    }
}
