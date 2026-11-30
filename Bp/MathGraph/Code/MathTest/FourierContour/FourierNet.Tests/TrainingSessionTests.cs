using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class TrainingSessionTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void TwoPlusTwoEpochsMatchFourContinuousEpochsWithoutMissingFrames()
    {
        string assets = GetAssetsDirectory();
        string previewImage = Path.Combine(assets, "c.png");
        string segmentedPath = GetModelPath();
        string continuousPath = GetModelPath();
        var settings = new TrainingSettings(Epochs: 4, Seed: 73, LearningRate: 0.002f, BatchSize: 5);
        var segmented = TrainingSession.Create(assets, settings, TestToken);
        var segmentedFrames = new List<TrainingFrame>();
        var continuousFrames = new List<TrainingFrame>();

        Assert.AreEqual(0, segmented.CompletedEpochs);
        segmented.TrainMore(segmentedPath, 2, settings.BatchSize, settings.LearningRate,
            segmentedFrames.Add, previewImage, cancellationToken: TestToken);
        Assert.AreEqual(2, segmented.CompletedEpochs);
        var segmentedReport = segmented.TrainMore(segmentedPath, 2, settings.BatchSize, settings.LearningRate,
            segmentedFrames.Add, previewImage, cancellationToken: TestToken);
        var continuous = TrainingSession.Create(assets, settings, TestToken);
        var continuousReport = continuous.TrainMore(continuousPath, settings.Epochs, settings.BatchSize,
            settings.LearningRate, continuousFrames.Add, previewImage, cancellationToken: TestToken);

        Assert.AreEqual(4, segmented.CompletedEpochs);
        Assert.AreEqual(4, continuous.CompletedEpochs);
        AssertFrameNumbers(segmentedFrames, [0, 1, 2, 3, 4], [2, 2, 2, 4, 4]);
        AssertFrameNumbers(continuousFrames, [0, 1, 2, 3, 4], [4, 4, 4, 4, 4]);
        AssertMatchingFrames(continuousFrames, segmentedFrames);
        Assert.AreEqual(continuousReport, segmentedReport);
        CollectionAssert.AreEqual(File.ReadAllBytes(continuousPath), File.ReadAllBytes(segmentedPath));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void LaterSegmentKeepsTheEarlierBestCheckpointWhenAllNewEpochsAreWorse()
    {
        string assets = GetAssetsDirectory();
        string previewImage = Path.Combine(assets, "c.png");
        string modelPath = GetModelPath();
        var settings = new TrainingSettings(Epochs: 4, Seed: 73, LearningRate: 0.002f, BatchSize: 5);
        var session = TrainingSession.Create(assets, settings, TestToken);
        var firstFrames = new List<TrainingFrame>();
        var laterFrames = new List<TrainingFrame>();

        var firstReport = session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate,
            firstFrames.Add, previewImage, cancellationToken: TestToken);
        byte[] firstCheckpoint = File.ReadAllBytes(modelPath);
        // The deliberately large step makes the second segment a worse validation candidate.
        var finalReport = session.TrainMore(modelPath, 2, settings.BatchSize, 1f,
            laterFrames.Add, previewImage, cancellationToken: TestToken);

        AssertFrameNumbers(laterFrames, [3, 4], [4, 4]);
        var earlierBest = firstFrames.Where(frame => frame.Epoch > 0).MinBy(frame => frame.ValidationLoss)!;
        double laterBest = laterFrames.Min(frame => frame.ValidationLoss);
        Assert.IsTrue(earlierBest.ValidationLoss < laterBest,
            $"The fixture must separate the global best ({earlierBest.ValidationLoss}) from the later best ({laterBest}).");
        Assert.AreEqual(earlierBest.ValidationLoss, finalReport.ValidationLoss);
        Assert.AreEqual(earlierBest.TrainingLoss, finalReport.TrainingLoss);
        Assert.AreEqual(firstReport, finalReport);
        CollectionAssert.AreEqual(firstCheckpoint, File.ReadAllBytes(modelPath));
        CollectionAssert.AreEqual(earlierBest.PreviewCoefficients,
            ContourModel.Load(modelPath).PredictImage(previewImage));
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void EarlySnapshotRestoresPredictionsForDifferentPreviewsAndStaysStable()
    {
        string assets = GetAssetsDirectory();
        string[] images = [Path.Combine(assets, "a.png"), Path.Combine(assets, "c.png")];
        string modelPath = GetModelPath();
        var settings = new TrainingSettings(Epochs: 4, Seed: 73, LearningRate: 0.002f, BatchSize: 5);
        var session = TrainingSession.Create(assets, settings, TestToken);
        var otherPreview = TrainingSession.Create(assets, settings, TestToken);
        var firstFrames = new List<TrainingFrame>();
        var otherFrames = new List<TrainingFrame>();
        var laterFrames = new List<TrainingFrame>();

        var firstPreviews = new List<float[]>();
        session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate, frame =>
        {
            firstFrames.Add(frame);
            firstPreviews.Add(frame.PreviewCoefficients.ToArray());
        }, images[0], cancellationToken: TestToken);
        otherPreview.TrainMore(GetModelPath(), 1, settings.BatchSize, settings.LearningRate,
            otherFrames.Add, images[1], cancellationToken: TestToken);
        AssertFrameNumbers(firstFrames, [0, 1, 2], [2, 2, 2]);
        AssertFrameNumbers(otherFrames, [0, 1], [1, 1]);
        var earlySnapshot = GetSnapshot(firstFrames[1]);
        float[][] expected = [firstPreviews[1], otherFrames[1].PreviewCoefficients.ToArray()];
        Assert.IsFalse(expected[0].SequenceEqual(expected[1]), "The early predictions must distinguish the two images.");
        for (int i = 0; i < images.Length; i++)
        {
            CollectionAssert.AreEqual(expected[i], earlySnapshot.PredictImage(images[i]), images[i]);
        }

        session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate,
            laterFrames.Add, images[0], cancellationToken: TestToken);

        AssertFrameNumbers(laterFrames, [3, 4], [4, 4]);
        var lateSnapshot = GetSnapshot(laterFrames[^1]);
        CollectionAssert.AreEqual(laterFrames[^1].PreviewCoefficients, lateSnapshot.PredictImage(images[0]));
        for (int i = 0; i < images.Length; i++)
        {
            float[] latePrediction = lateSnapshot.PredictImage(images[i]);
            Assert.IsFalse(expected[i].SequenceEqual(latePrediction), $"Later training did not change {images[i]}.");
            CollectionAssert.AreEqual(expected[i], earlySnapshot.PredictImage(images[i]),
                $"The early snapshot changed after training continued: {images[i]}.");
        }
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void CancelledSegmentKeepsCommittedWeightsAndRetryMatchesUninterruptedTraining()
    {
        string assets = GetAssetsDirectory();
        string previewImage = Path.Combine(assets, "c.png");
        string modelPath = GetModelPath();
        string continuousPath = GetModelPath();
        var settings = new TrainingSettings(Epochs: 4, Seed: 73, LearningRate: 0.002f, BatchSize: 5);
        var session = TrainingSession.Create(assets, settings, TestToken);
        var continuous = TrainingSession.Create(assets, settings, TestToken);
        var cancelledFrames = new List<TrainingFrame>();
        var retryFrames = new List<TrainingFrame>();
        var continuousFrames = new List<TrainingFrame>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);

        session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate, cancellationToken: TestToken);
        byte[] committedCheckpoint = File.ReadAllBytes(modelPath);
        var error = Assert.ThrowsException<OperationCanceledException>(() =>
            session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate, frame =>
            {
                cancelledFrames.Add(frame);
                Assert.AreEqual(2, session.CompletedEpochs, "In-flight epochs must not be committed.");
                if (frame.Epoch == 4)
                {
                    cancellation.Cancel();
                }
            }, previewImage, cancellationToken: cancellation.Token));

        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.AreEqual(2, session.CompletedEpochs);
        AssertFrameNumbers(cancelledFrames, [3, 4], [4, 4]);
        CollectionAssert.AreEqual(committedCheckpoint, File.ReadAllBytes(modelPath));

        var retryReport = session.TrainMore(modelPath, 2, settings.BatchSize, settings.LearningRate,
            retryFrames.Add, previewImage, cancellationToken: TestToken);
        var continuousReport = continuous.TrainMore(continuousPath, 4, settings.BatchSize, settings.LearningRate,
            continuousFrames.Add, previewImage, cancellationToken: TestToken);

        Assert.AreEqual(4, session.CompletedEpochs);
        AssertFrameNumbers(retryFrames, [3, 4], [4, 4]);
        AssertMatchingFrames(continuousFrames.Skip(3).ToArray(), cancelledFrames);
        AssertMatchingFrames(continuousFrames.Skip(3).ToArray(), retryFrames);
        Assert.AreEqual(continuousReport, retryReport);
        CollectionAssert.AreEqual(File.ReadAllBytes(continuousPath), File.ReadAllBytes(modelPath));
    }

    private CancellationToken TestToken => TestContext.CancellationTokenSource.Token;

    private static void AssertFrameNumbers(IReadOnlyList<TrainingFrame> frames, int[] epochs, int[] totals)
    {
        CollectionAssert.AreEqual(epochs, frames.Select(frame => frame.Epoch).ToArray());
        CollectionAssert.AreEqual(totals, frames.Select(frame => frame.TotalEpochs).ToArray());
    }

    private static void AssertMatchingFrames(IReadOnlyList<TrainingFrame> expected, IReadOnlyList<TrainingFrame> actual)
    {
        Assert.AreEqual(expected.Count, actual.Count);
        foreach (var (reference, frame) in expected.Zip(actual))
        {
            string context = $"Epoch {reference.Epoch}";
            Assert.AreEqual(reference.Epoch, frame.Epoch, context);
            Assert.AreEqual(reference.TrainingLoss, frame.TrainingLoss, context);
            Assert.AreEqual(reference.ValidationLoss, frame.ValidationLoss, context);
            Assert.AreEqual(reference.LearningRate, frame.LearningRate, context);
            Assert.AreEqual(reference.PreviewImage, frame.PreviewImage, context);
            CollectionAssert.AreEqual(reference.PreviewCoefficients, frame.PreviewCoefficients, context);
        }
    }

    private static ContourModel GetSnapshot(TrainingFrame frame) =>
        frame.Snapshot ?? throw new AssertFailedException($"Epoch {frame.Epoch} has no model snapshot.");

    private static string GetAssetsDirectory()
    {
        string root = typeof(TrainingSessionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "FourierContourDirectory").Value
            ?? throw new InvalidOperationException("Missing FourierContour source directory metadata.");
        return Path.Combine(root, "Assets");
    }

    private string GetModelPath()
    {
        string path = Path.Combine(TestContext.TestResultsDirectory ?? Path.GetTempPath(), $"contour-session-{Guid.NewGuid():N}.bin");
        TestContext.WriteLine($"Model path: {path}");
        return path;
    }
}
