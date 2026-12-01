using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FourierContour.Wpf;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ContourPath = System.Windows.Shapes.Path;
using EpicycleWindow = FourierEpicycles.Wpf.MainWindow;
using static FourierContour.Tests.MainWindowReplayTests;

namespace FourierContour.Tests;

[TestClass]
public sealed class GalleryContinuationTests
{
    [STATestMethod]
    [TestCategory("Training")]
    public void RapidGalleryNavigationUsesTheSelectedFrameOrSavedBestWeights()
    {
        var settings = new TrainingSettings(Epochs: 3, Seed: 73);
        WithWindow((window, directory) =>
        {
            string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
            string initialImage = Path.Combine(assets, "1.png");
            string galleryImage = Path.Combine(assets, "a.png");
            var expectedFrames = new List<TrainingFrame>();
            var expectedBest = ContourTrainer.Train(assets, Path.Combine(directory, "reference.bin"),
                settings, expectedFrames.Add);

            var runs = Find<ComboBox>(window, "RunSelector");
            var frames = Find<ComboBox>(window, "FrameSelector");
            var gallery = Find<ComboBox>(window, "GallerySelector");
            var best = Find<Button>(window, "BestButton");
            StartTraining(window, settings);
            Assert.AreEqual(1, runs.Items.Count);
            Assert.AreEqual(settings.Epochs + 1, frames.Items.Count);
            object run = runs.SelectedItem;
            var diskModel = ContourModel.Load((string)best.ToolTip);

            // Epoch zero predicts the mean contour regardless of the input image.
            TrainingFrame historicalFrame = expectedFrames[1];
            frames.SelectedIndex = historicalFrame.Epoch;
            object selectedFrame = frames.SelectedItem;
            AssertFrame(window, historicalFrame, initialImage);
            Assert.AreEqual(0, gallery.SelectedIndex);

            var historicalWeights = historicalFrame.Snapshot!;
            Assert.IsFalse(Predict(historicalWeights, initialImage).SequenceEqual(Predict(historicalWeights, galleryImage)),
                "The fixture must distinguish the default image from the selected image.");
            Assert.IsFalse(Predict(historicalWeights, galleryImage).SequenceEqual(Predict(diskModel, galleryImage)),
                "The fixture must distinguish the historical frame from the saved best weights.");

            SwitchRapidlyToA();
            AssertFrame(window, historicalFrame, galleryImage);
            Assert.AreSame(selectedFrame, frames.SelectedItem);
            Assert.AreSame(run, runs.SelectedItem);

            Click(best);
            Assert.IsFalse(best.IsEnabled, "Checkpoint preview should be busy.");
            Assert.AreEqual(-1, frames.SelectedIndex);
            AssertPreview(window, galleryImage, Predict(diskModel, galleryImage));
            Assert.IsTrue(best.IsEnabled);

            gallery.SelectedIndex = 0;
            AssertPreview(window, initialImage, Predict(diskModel, initialImage));
            SwitchRapidlyToA();
            AssertPreview(window, galleryImage, Predict(diskModel, galleryImage));
            AssertMetrics(window, expectedBest.TrainingLoss, expectedBest.ValidationLoss);
            Assert.AreEqual(-1, frames.SelectedIndex, "Gallery navigation must stay in checkpoint preview mode.");
            Assert.AreSame(run, runs.SelectedItem);

            void SwitchRapidlyToA()
            {
                var next = Find<Button>(window, "NextImageButton");
                var previous = Find<Button>(window, "PreviousImageButton");
                // b -> c -> b -> a, without pumping the Dispatcher between requests.
                gallery.SelectedIndex = 3;
                Assert.IsTrue(next.IsEnabled);
                Click(next);
                Assert.AreEqual(4, gallery.SelectedIndex);
                Assert.IsTrue(previous.IsEnabled);
                Click(previous);
                Assert.AreEqual(3, gallery.SelectedIndex);
                Click(previous);
                Assert.AreEqual(2, gallery.SelectedIndex);
                Assert.AreEqual(galleryImage, Find<TextBlock>(window, "ImagePathText").ToolTip);
            }
        });
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void ContinuingKeepsHistoricalFramesPlayableOnOtherImagesAndNewRunStartsFresh()
    {
        const int additionalEpochs = 2;
        const float continuationRate = 0.0009f;
        var settings = new TrainingSettings(Epochs: 3, Seed: 73, MaxInputSide: 64);
        var freshSettings = settings with { Epochs = 1, Seed = 74, MaxInputSide = 96 };
        WithWindow((window, directory) =>
        {
            string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
            string historicalImage = Path.Combine(assets, "2.png");
            string alternateImage = Path.Combine(assets, "a.png");
            string referencePath = Path.Combine(directory, "reference.bin");
            var expectedFrames = new List<TrainingFrame>();
            var reference = TrainingSession.Create(assets, settings);
            reference.TrainMore(referencePath, settings.Epochs, settings.BatchSize, settings.LearningRate, expectedFrames.Add);
            reference.TrainMore(referencePath, additionalEpochs, settings.BatchSize, continuationRate, expectedFrames.Add);
            int totalEpochs = settings.Epochs + additionalEpochs;

            var runs = Find<ComboBox>(window, "RunSelector");
            var frames = Find<ComboBox>(window, "FrameSelector");
            var gallery = Find<ComboBox>(window, "GallerySelector");
            var best = Find<Button>(window, "BestButton");
            var additional = Find<TextBox>(window, "AdditionalEpochsInput");
            var resume = Find<Button>(window, "ContinueTrainingButton");
            StartTraining(window, settings);
            object firstRun = runs.SelectedItem;
            object[] originalFrames = frames.Items.Cast<object>().ToArray();
            Assert.AreEqual(settings.Epochs + 1, originalFrames.Length);
            string firstCheckpoint = (string)best.ToolTip;
            var maxInputSide = Find<TextBox>(window, "MaxInputSideInput");
            Assert.IsTrue(maxInputSide.IsEnabled);
            var initialModel = ContourModel.Load(firstCheckpoint);
            Assert.AreEqual(settings.MaxInputSide, initialModel.MaxInputSide);

            frames.SelectedIndex = 1;
            gallery.SelectedIndex = 1;
            AssertFrame(window, expectedFrames[1], historicalImage);
            Assert.IsTrue(additional.IsEnabled);
            additional.Text = additionalEpochs.ToString(CultureInfo.CurrentCulture);
            Find<TextBox>(window, "RateInput").Text = continuationRate.ToString(CultureInfo.CurrentCulture);
            maxInputSide.Text = freshSettings.MaxInputSide.ToString(CultureInfo.CurrentCulture);
            Find<TextBox>(window, "SeedInput").Text = string.Empty;
            Find<TextBox>(window, "EpochsInput").Text = string.Empty;
            TrainAndWait(window, resume, totalEpochs);
            StringAssert.Contains(Find<TextBlock>(window, "StatusText").Text, "归一化几何边界损失");

            Assert.AreEqual(1, runs.Items.Count, "Continuation must not create another run.");
            Assert.AreSame(firstRun, runs.SelectedItem);
            Assert.AreEqual(totalEpochs + 1, frames.Items.Count, "Continuation must append exactly two frames.");
            CollectionAssert.AreEqual(originalFrames, frames.Items.Cast<object>().Take(originalFrames.Length).ToArray());
            Assert.AreEqual(totalEpochs, frames.SelectedIndex);
            AssertFrame(window, expectedFrames[totalEpochs], historicalImage);
            frames.SelectedIndex = totalEpochs - 1;
            AssertFrame(window, expectedFrames[totalEpochs - 1], historicalImage);
            Assert.AreEqual(firstCheckpoint, best.ToolTip);
            Assert.IsTrue(File.ReadAllBytes(referencePath).AsSpan().SequenceEqual(File.ReadAllBytes(firstCheckpoint)),
                "Continuation should save the same global best as the independently continued session.");

            frames.SelectedIndex = 1;
            Assert.AreSame(originalFrames[1], frames.SelectedItem);
            AssertFrame(window, expectedFrames[1], historicalImage);
            var next = Find<Button>(window, "NextImageButton");
            Assert.IsTrue(next.IsEnabled);
            Click(next);
            Assert.AreEqual(2, gallery.SelectedIndex);
            AssertFrame(window, expectedFrames[1], alternateImage);
            Assert.AreSame(originalFrames[1], frames.SelectedItem);

            var freshFrames = new List<TrainingFrame>();
            string freshReferencePath = Path.Combine(directory, "fresh-reference.bin");
            ContourTrainer.Train(assets, freshReferencePath, freshSettings, freshFrames.Add);
            StartTraining(window, freshSettings);
            Assert.AreEqual(2, runs.Items.Count);
            Assert.AreEqual(1, runs.SelectedIndex);
            Assert.AreEqual(freshSettings.Epochs + 1, frames.Items.Count);
            Assert.IsFalse(frames.Items.Cast<object>().Any(frame => Array.IndexOf(originalFrames, frame) >= 0));
            Assert.AreNotEqual(firstCheckpoint, best.ToolTip);
            Assert.AreEqual(freshSettings.Epochs, frames.SelectedIndex);
            AssertFrame(window, freshFrames[1], alternateImage);
            frames.SelectedIndex = 0;
            AssertFrame(window, freshFrames[0], alternateImage);
            Assert.IsTrue(maxInputSide.IsEnabled);
            string freshCheckpoint = (string)best.ToolTip;
            CollectionAssert.AreEqual(File.ReadAllBytes(freshReferencePath), File.ReadAllBytes(freshCheckpoint));
            var freshModel = ContourModel.Load(freshCheckpoint);
            Assert.AreEqual(freshSettings.MaxInputSide, freshModel.MaxInputSide);

            frames.SelectedIndex = 1;
            object freshFrame = frames.SelectedItem;
            gallery.SelectedIndex = 1;
            AssertFrame(window, freshFrames[1], historicalImage);
            gallery.SelectedIndex = 2;
            AssertFrame(window, freshFrames[1], alternateImage);
            Assert.AreSame(freshFrame, frames.SelectedItem);
            AssertReloadedPreview(freshModel);

            runs.SelectedIndex = 0;
            Assert.AreSame(firstRun, runs.SelectedItem);
            Assert.AreEqual(totalEpochs + 1, frames.Items.Count);
            Assert.AreEqual(firstCheckpoint, best.ToolTip);
            frames.SelectedIndex = 1;
            Assert.AreSame(originalFrames[1], frames.SelectedItem);
            AssertFrame(window, expectedFrames[1], alternateImage);
            var continuedModel = ContourModel.Load(firstCheckpoint);
            Assert.AreEqual(settings.MaxInputSide, continuedModel.MaxInputSide);
            AssertReloadedPreview(continuedModel);

            void AssertReloadedPreview(ContourModel model)
            {
                Click(best);
                Assert.AreEqual(-1, frames.SelectedIndex);
                AssertPreview(window, alternateImage, model.PredictImage(alternateImage));
            }
        });
    }

    [STATestMethod]
    [TestCategory("Training")]
    public void OpenEpicyclesUsesTheDisplayedHistoryFrameAndKeepsEditsLocal()
    {
        var settings = new TrainingSettings(Epochs: 3, Seed: 73);
        WithWindow((window, _) =>
        {
            var open = window.FindName("OpenEpicyclesButton") as Button;
            Assert.IsNotNull(open, "Expected the workbench's OpenEpicyclesButton.");
            Assert.IsFalse(open.IsEnabled, "There is no prediction before training.");

            StartTraining(window, settings);
            var gallery = Find<ComboBox>(window, "GallerySelector");
            var frames = Find<ComboBox>(window, "FrameSelector");
            var formula = Find<TextBox>(window, "FormulaText");
            var title = Find<TextBlock>(window, "PreviewTitle");
            var image = Find<Image>(window, "OriginalImage");
            var best = Find<Button>(window, "BestButton");

            string imagePath = Path.Combine(AppContext.BaseDirectory, "Assets", "a.png");
            gallery.SelectedItem = gallery.Items.Cast<object>().Single(item =>
                Equals(TypeDescriptor.GetProperties(item)["Path"]?.GetValue(item), imagePath));
            WaitForPreview();
            float[] latest = ReadDisplayedCoefficients();

            frames.SelectedIndex = 1;
            WaitForPreview();
            float[] historical = ReadDisplayedCoefficients();
            var bestPrediction = ContourModel.Load((string)best.ToolTip).PredictImage(imagePath);
            Assert.IsFalse(historical.SequenceEqual(latest), "The selected epoch must differ from the latest frame.");
            Assert.IsFalse(historical.SequenceEqual(bestPrediction), "The selected epoch must differ from the best checkpoint.");
            Assert.IsTrue(open.IsEnabled, "Displaying the historical frame should enable the button.");

            var first = OpenWindow();
            FourierLabWindowTests.AssertTrajectory(first, historical);
            float[] edited = (float[])historical.Clone();
            edited[0] += 0.25f;
            ((TextBox)first.FindName("OffsetX")).Text = edited[0].ToString("R", CultureInfo.InvariantCulture);
            Click((Button)first.FindName("ApplyButton"));
            FourierLabWindowTests.AssertTrajectory(first, edited);
            CollectionAssert.AreEqual(historical, ReadDisplayedCoefficients(), "Editing the child must not change the workbench.");

            var second = OpenWindow();
            FourierLabWindowTests.AssertTrajectory(second, historical);

            Click(best);
            AssertPreview(window, imagePath, bestPrediction);
            Assert.IsTrue(open.IsEnabled, "Displaying a standalone prediction should enable the button.");
            FourierLabWindowTests.AssertTrajectory(OpenWindow(), bestPrediction);

            void WaitForPreview()
            {
                WaitUntil(window.Dispatcher, () => formula.Text.Length != 0 && Equals(image.ToolTip, imagePath),
                    () => $"Expected a preview for {imagePath}; {title.ToolTip}");
                StringAssert.Contains(title.Text, frames.SelectedItem.ToString());
            }

            float[] ReadDisplayedCoefficients() => Find<DataGrid>(window, "CoefficientsGrid").Items.Cast<object>()
                .Select(row => float.Parse((string)TypeDescriptor.GetProperties(row)["Value"]!.GetValue(row)!,
                    CultureInfo.InvariantCulture)).ToArray();

            EpicycleWindow OpenWindow()
            {
                var before = VisibleEpicycleWindows();
                // A modal regression must fail rather than block the STA inside the click handler.
                var watchdog = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(2)
                };
                bool clickBlocked = false;
                watchdog.Tick += (_, _) =>
                {
                    clickBlocked = true;
                    watchdog.Stop();
                    foreach (var child in VisibleEpicycleWindows().Except(before).ToArray())
                    {
                        child.Close();
                    }
                };
                watchdog.Start();
                try
                {
                    Click(open);
                }
                finally
                {
                    watchdog.Stop();
                }
                Assert.IsFalse(clickBlocked, "The click must return without waiting for a window to close.");
                var created = VisibleEpicycleWindows().Except(before).ToArray();
                try
                {
                    Assert.AreEqual(1, created.Length, "Each click must show one new epicycle window.");
                    var opened = created[0];
                    Assert.AreSame(window, opened.Owner);
                    Assert.IsTrue(window.OwnedWindows.Cast<Window>().Contains(opened));
                    Assert.IsTrue(opened.IsVisible);
                    return opened;
                }
                finally
                {
                    foreach (var unowned in created.Where(child => child.Owner != window))
                    {
                        unowned.Close();
                    }
                }
            }

            EpicycleWindow[] VisibleEpicycleWindows() => PresentationSource.CurrentSources.Cast<PresentationSource>()
                .Where(source => source.Dispatcher == window.Dispatcher)
                .Select(source => source.RootVisual).OfType<EpicycleWindow>()
                .Where(child => child.IsVisible).ToArray();
        });
    }

    private static void WithWindow(Action<MainWindow, string> test)
    {
        string directory = Directory.CreateTempSubdirectory("FourierNet.Gallery-").FullName;
        var dispatcher = Dispatcher.CurrentDispatcher;
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            var window = new MainWindow(directory)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000
            };
            try
            {
                window.Show();
                var gallery = Find<ComboBox>(window, "GallerySelector");
                WaitUntil(dispatcher, () => gallery.IsEnabled && gallery.Items.Count > 0,
                    () => $"Gallery did not load. {Find<TextBlock>(window, "StatusText").Text}");
                test(window, directory);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void StartTraining(MainWindow window, TrainingSettings settings)
    {
        Find<TextBox>(window, "EpochsInput").Text = settings.Epochs.ToString(CultureInfo.CurrentCulture);
        Find<TextBox>(window, "SeedInput").Text = settings.Seed.ToString(CultureInfo.CurrentCulture);
        Find<TextBox>(window, "BatchInput").Text = settings.BatchSize.ToString(CultureInfo.CurrentCulture);
        Find<TextBox>(window, "RateInput").Text = settings.LearningRate.ToString(CultureInfo.CurrentCulture);
        Find<TextBox>(window, "MaxInputSideInput").Text = settings.MaxInputSide.ToString(CultureInfo.CurrentCulture);
        TrainAndWait(window, Find<Button>(window, "TrainButton"), settings.Epochs);
    }

    private static void TrainAndWait(MainWindow window, Button button, int completedEpochs)
    {
        var train = Find<Button>(window, "TrainButton");
        var status = Find<TextBlock>(window, "StatusText");
        var progress = Find<ProgressBar>(window, "TrainingProgress");
        var frames = Find<ComboBox>(window, "FrameSelector");
        Assert.IsTrue(button.IsEnabled, status.Text);
        Click(button);
        Assert.IsFalse(train.IsEnabled, status.Text);
        WaitUntil(window.Dispatcher, () => train.IsEnabled, () => status.Text);
        Assert.IsTrue(Find<Button>(window, "BestButton").IsEnabled, status.Text);
        Assert.IsFalse(progress.IsIndeterminate, status.Text);
        Assert.AreEqual((double)completedEpochs, progress.Value, status.Text);
        // Training can finish before the last cross-image frame has been selected by the preview pipeline.
        WaitUntil(window.Dispatcher, () => frames.SelectedIndex == completedEpochs,
            () => $"Expected final frame {completedEpochs}; selected {frames.SelectedIndex}. {status.Text}");
    }

    private static void AssertFrame(MainWindow window, TrainingFrame expected, string imagePath)
    {
        var frames = Find<ComboBox>(window, "FrameSelector");
        Assert.AreEqual(expected.Epoch, frames.SelectedIndex);
        Assert.IsNotNull(expected.Snapshot, $"Reference snapshot for epoch {expected.Epoch} is missing.");
        AssertPreview(window, imagePath, Predict(expected.Snapshot, imagePath));
        StringAssert.Contains(Find<TextBlock>(window, "PreviewTitle").Text, frames.SelectedItem.ToString());
        AssertMetrics(window, expected.TrainingLoss, expected.ValidationLoss);
        const string lossName = "归一化几何边界损失";
        Assert.AreEqual(lossName, Find<TextBlock>(window, "CheckpointTitle").Text);
        Assert.AreEqual($"训练：{lossName}", Find<TextBlock>(window, "TrainingLossLabel").Text);
        Assert.AreEqual($"验证：{lossName}", Find<TextBlock>(window, "ValidationLossLabel").Text);
        Assert.AreEqual(expected.LearningRate.ToString("G5", CultureInfo.CurrentCulture),
            Find<TextBlock>(window, "FrameRateText").Text);
    }

    private static float[] Predict(ContourModel model, string path) => model.PredictImage(path);

    private static void AssertPreview(MainWindow window, string imagePath, float[] expected)
    {
        var formula = Find<TextBox>(window, "FormulaText");
        var title = Find<TextBlock>(window, "PreviewTitle");
        var image = Find<Image>(window, "OriginalImage");
        WaitUntil(window.Dispatcher, () => formula.Text.Length != 0,
            () => $"Expected preview for {imagePath}; {title.ToolTip}; {Find<TextBlock>(window, "StatusText").Text}");
        Assert.AreEqual(imagePath, image.ToolTip);
        Assert.IsInstanceOfType<BitmapSource>(image.Source);
        var actualBitmap = (BitmapSource)image.Source;
        var expectedBitmap = new BitmapImage();
        expectedBitmap.BeginInit();
        expectedBitmap.CacheOption = BitmapCacheOption.OnLoad;
        expectedBitmap.UriSource = new Uri(imagePath);
        expectedBitmap.EndInit();
        Assert.AreEqual(expectedBitmap.PixelWidth, actualBitmap.PixelWidth);
        Assert.AreEqual(expectedBitmap.PixelHeight, actualBitmap.PixelHeight);
        Assert.IsTrue(ReadBgraPixels(expectedBitmap).AsSpan().SequenceEqual(ReadBgraPixels(actualBitmap)), imagePath);

        Assert.AreEqual(ContourData.FormatFormula(expected), formula.Text, $"{title.Text}: {imagePath}");
        var coefficients = Find<DataGrid>(window, "CoefficientsGrid").Items.Cast<object>()
            .Select(row => TypeDescriptor.GetProperties(row)["Value"]?.GetValue(row)).ToArray();
        CollectionAssert.AreEqual(expected.Select(value => value.ToString("G9", CultureInfo.InvariantCulture)).ToArray(),
            coefficients, $"{title.Text}: {imagePath}");

        var points = ContourData.Decode(expected, 512);
        var geometry = Find<ContourPath>(window, "PredictedContour").Data;
        Assert.IsNotNull(geometry);
        var bounds = geometry.Bounds;
        const double pixelTolerance = 0.001;
        Assert.AreEqual(points.Min(point => point.X) * actualBitmap.PixelWidth, bounds.Left, pixelTolerance);
        Assert.AreEqual(points.Max(point => point.X) * actualBitmap.PixelWidth, bounds.Right, pixelTolerance);
        Assert.AreEqual(points.Min(point => point.Y) * actualBitmap.PixelHeight, bounds.Top, pixelTolerance);
        Assert.AreEqual(points.Max(point => point.Y) * actualBitmap.PixelHeight, bounds.Bottom, pixelTolerance);
    }

    private static byte[] ReadBgraPixels(BitmapSource bitmap)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static void AssertMetrics(MainWindow window, double trainingLoss, double validationLoss)
    {
        Assert.AreEqual(trainingLoss.ToString("G5", CultureInfo.CurrentCulture), Find<TextBlock>(window, "TrainingLossText").Text);
        Assert.AreEqual(validationLoss.ToString("G5", CultureInfo.CurrentCulture), Find<TextBlock>(window, "ValidationLossText").Text);
    }
}
