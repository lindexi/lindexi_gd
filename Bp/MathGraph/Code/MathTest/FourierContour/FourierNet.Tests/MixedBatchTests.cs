using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class MixedBatchTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    [DataRow(8, 7, 7)]
    [DataRow(1, 52, 0)]
    public void ReportsActualMixedOptimizerBatches(int batchSize, int expectedBatches, int expectedMixedBatches)
    {
        string root = typeof(MixedBatchTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        string assets = Path.Combine(root, "Assets");
        string modelPath = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"mixed-{Guid.NewGuid():N}.bin");
        var frames = new List<TrainingFrame>();
        int updates = 0;
        var settings = new TrainingSettings(Epochs: 1, BatchSize: batchSize);

        ContourTrainer.Train(assets, modelPath, settings, frames.Add, readLearningRate: () =>
        {
            updates++;
            return settings.LearningRate;
        }, cancellationToken: TestContext.CancellationTokenSource.Token);

        Assert.AreEqual((expectedBatches, expectedMixedBatches, expectedBatches),
            (frames[^1].Batches, frames[^1].MixedBatches, updates - 1)); // The initial frame also reads the rate.
    }
}
