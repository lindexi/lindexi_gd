using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class TrainingProgressTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void TrainingFramesPreserveReplayAndMatchTheSavedBestCheckpoint()
    {
        string assets = GetAssetsDirectory();
        string previewImage = Path.Combine(assets, "c.png");
        string modelPath = GetModelPath();
        var settings = new TrainingSettings(Epochs: 4, Seed: 73, LearningRate: 0.002f, BatchSize: 5);
        var frames = new List<TrainingFrame>();
        var snapshots = new List<float[]>();

        var report = ContourTrainer.Train(assets, modelPath, settings, frame =>
        {
            frames.Add(frame);
            snapshots.Add((float[])frame.PreviewCoefficients.Clone());
        }, previewImage, cancellationToken: TestContext.CancellationTokenSource.Token);

        CollectionAssert.AreEqual(Enumerable.Range(0, settings.Epochs + 1).ToArray(),
            frames.Select(frame => frame.Epoch).ToArray());
        Assert.AreEqual(report.InitialTrainingLoss, frames[0].TrainingLoss);
        Assert.AreEqual(report.InitialLoss, frames[0].ValidationLoss);
        Assert.AreNotEqual(frames[0].TrainingLoss, frames[1].TrainingLoss);
        Assert.IsFalse(frames[0].PreviewCoefficients.SequenceEqual(frames[1].PreviewCoefficients),
            "The first optimizer epoch should change the preview prediction.");

        var coefficientArrays = new HashSet<float[]>(ReferenceEqualityComparer.Instance);
        foreach (var (frame, snapshot) in frames.Zip(snapshots))
        {
            Assert.AreEqual(settings.Epochs, frame.TotalEpochs);
            Assert.AreEqual(settings.LearningRate, frame.LearningRate);
            Assert.AreEqual(previewImage, frame.PreviewImage);
            Assert.IsTrue(double.IsFinite(frame.TrainingLoss) && frame.TrainingLoss >= 0);
            Assert.IsTrue(double.IsFinite(frame.ValidationLoss) && frame.ValidationLoss >= 0);
            Assert.AreEqual(2 + 4 * ContourData.Order, frame.PreviewCoefficients.Length);
            Assert.IsTrue(Array.TrueForAll(frame.PreviewCoefficients, float.IsFinite));
            Assert.IsTrue(coefficientArrays.Add(frame.PreviewCoefficients), "Replay frames must not share coefficient arrays.");
            CollectionAssert.AreEqual(snapshot, frame.PreviewCoefficients, $"Epoch {frame.Epoch} changed after it was reported.");
        }

        var best = frames.Skip(1).OrderBy(frame => frame.ValidationLoss).First();
        Assert.AreEqual(best.ValidationLoss, report.ValidationLoss);
        Assert.AreEqual(best.TrainingLoss, report.TrainingLoss);
        var savedPrediction = ContourModel.Load(modelPath).PredictImage(previewImage);
        CollectionAssert.AreEqual(best.PreviewCoefficients, savedPrediction);
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void ChangingTheLiveLearningRateChangesSubsequentTraining()
    {
        string assets = GetAssetsDirectory();
        var settings = new TrainingSettings(Epochs: 2, Seed: 19, LearningRate: 0.0002f, BatchSize: 13);
        const float updatedRate = 0.003f;
        float liveRate = settings.LearningRate;
        var fixedFrames = new List<TrainingFrame>();
        var liveFrames = new List<TrainingFrame>();
        var token = TestContext.CancellationTokenSource.Token;

        ContourTrainer.Train(assets, GetModelPath(), settings, fixedFrames.Add, cancellationToken: token);
        ContourTrainer.Train(assets, GetModelPath(), settings, frame =>
        {
            liveFrames.Add(frame);
            if (frame.Epoch == 1)
            {
                liveRate = updatedRate;
            }
        }, readLearningRate: () => liveRate, cancellationToken: token);

        CollectionAssert.AreEqual(new[] { settings.LearningRate, settings.LearningRate, updatedRate },
            liveFrames.Select(frame => frame.LearningRate).ToArray());
        Assert.AreEqual(settings.LearningRate, fixedFrames[^1].LearningRate);
        CollectionAssert.AreEqual(fixedFrames[1].PreviewCoefficients, liveFrames[1].PreviewCoefficients,
            "The runs should agree before the learning rate changes.");
        Assert.AreNotEqual(fixedFrames[^1].TrainingLoss, liveFrames[^1].TrainingLoss);
        Assert.IsFalse(fixedFrames[^1].PreviewCoefficients.SequenceEqual(liveFrames[^1].PreviewCoefficients),
            "Changing the reported rate must also change the trained prediction.");
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void CancellingAtTheFinalFrameLeavesTheExistingModelFileUntouched()
    {
        string assets = GetAssetsDirectory();
        string modelPath = GetModelPath();
        byte[] originalContents = [0x46, 0x43, 0x00, 0xFF];
        File.WriteAllBytes(modelPath, originalContents);
        var settings = new TrainingSettings(Epochs: 1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationTokenSource.Token);
        var reportedEpochs = new List<int>();

        var error = Assert.ThrowsException<OperationCanceledException>(() =>
            ContourTrainer.Train(assets, modelPath, settings, frame =>
            {
                reportedEpochs.Add(frame.Epoch);
                if (frame.Epoch == settings.Epochs)
                {
                    cancellation.Cancel();
                }
            }, cancellationToken: cancellation.Token));

        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        CollectionAssert.AreEqual(new[] { 0, settings.Epochs }, reportedEpochs.ToArray());
        CollectionAssert.AreEqual(originalContents, File.ReadAllBytes(modelPath));
    }

    private static string GetAssetsDirectory()
    {
        string root = typeof(TrainingProgressTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        return Path.Combine(root, "Assets");
    }

    private string GetModelPath()
    {
        string path = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"contour-progress-{Guid.NewGuid():N}.bin");
        TestContext.WriteLine($"Model path: {path}");
        return path;
    }
}
