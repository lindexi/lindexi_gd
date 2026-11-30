using System.ComponentModel;
using System.Diagnostics;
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

namespace FourierContour.Tests;

[TestClass]
public sealed class MainWindowReplayTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [TestCategory("Training")]
    public void DefaultTrainingAndRetrainingReplayRealFramesAt1052By700()
    {
        const int width = 1052;
        const int height = 700;
        string modelDirectory = Directory.CreateTempSubdirectory("FourierNet.Wpf-").FullName;
        var window = new MainWindow(modelDirectory)
        {
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000
        };
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        try
        {
            window.Show();
            var train = Find<Button>(window, "TrainButton");
            var status = Find<TextBlock>(window, "StatusText");
            var runs = Find<ComboBox>(window, "RunSelector");
            var frames = Find<ComboBox>(window, "FrameSelector");
            var best = Find<Button>(window, "BestButton");
            var progress = Find<ProgressBar>(window, "TrainingProgress");
            var defaults = new TrainingSettings();
            var seedInput = Find<TextBox>(window, "SeedInput");
            Assert.AreEqual(defaults.Seed, int.Parse(seedInput.Text, CultureInfo.CurrentCulture));
            Assert.AreEqual(defaults.Epochs, int.Parse(Find<TextBox>(window, "EpochsInput").Text, CultureInfo.CurrentCulture));
            Assert.AreEqual(defaults.BatchSize, int.Parse(Find<TextBox>(window, "BatchInput").Text, CultureInfo.CurrentCulture));
            Assert.AreEqual(defaults.LearningRate, float.Parse(Find<TextBox>(window, "RateInput").Text, CultureInfo.CurrentCulture));

            StartAndWait();
            Assert.AreEqual(1, runs.Items.Count);
            int firstRunFrameCount = frames.Items.Count;
            Assert.IsTrue(firstRunFrameCount > 2, "Expected initial, intermediate and final frames.");
            var firstLatest = ReadFrame(window);
            frames.SelectedIndex = 1;
            var firstEarly = ReadFrame(window);
            Assert.AreNotEqual(firstLatest.Title, firstEarly.Title);
            Assert.AreNotEqual(firstLatest.TrainingLoss, firstEarly.TrainingLoss);
            Assert.AreNotEqual(firstLatest.ValidationLoss, firstEarly.ValidationLoss);
            Assert.AreNotEqual(firstLatest.Geometry, firstEarly.Geometry);
            Assert.AreNotEqual(firstLatest.Coefficients, firstEarly.Coefficients);
            Assert.AreNotEqual(firstLatest.Formula, firstEarly.Formula);
            string firstPath = GetCheckpointPath(best, modelDirectory);

            // A different seed makes a stale view from the second run distinguishable from the first run.
            seedInput.Text = (defaults.Seed + 1).ToString(CultureInfo.CurrentCulture);
            StartAndWait();
            Assert.AreEqual(2, runs.Items.Count);
            Assert.AreEqual(1, runs.SelectedIndex);
            var secondLatest = ReadFrame(window);
            Assert.AreNotEqual(firstLatest.Coefficients, secondLatest.Coefficients);
            Assert.AreNotEqual(firstPath, GetCheckpointPath(best, modelDirectory));

            runs.SelectedIndex = 0;
            Assert.AreEqual(firstRunFrameCount, frames.Items.Count);
            Assert.AreEqual(firstRunFrameCount - 1, frames.SelectedIndex);
            Assert.AreEqual(firstLatest, ReadFrame(window), "Selecting the old run must restore its own final frame.");
            frames.SelectedIndex = 1;
            Assert.AreEqual(firstEarly, ReadFrame(window), "Selecting an old epoch must restore its metrics, image, overlay, coefficients and formula.");
            TestContext.WriteLine($"First run: {firstRunFrameCount} frames; {firstEarly.Title}: train={firstEarly.TrainingLoss:G5}, validation={firstEarly.ValidationLoss:G5}; " +
                $"{firstLatest.Title}: train={firstLatest.TrainingLoss:G5}, validation={firstLatest.ValidationLoss:G5}.");

            var screenshotDirectory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "TestScreenshots",
                $"workbench-{Guid.NewGuid():N}"));
            Capture(window, screenshotDirectory.FullName, "1052x700-replay.png", width, height);

            Assert.AreEqual(firstPath, GetCheckpointPath(best, modelDirectory));
            Click(best);
            Assert.IsFalse(best.IsEnabled, "Loading the checkpoint should enter prediction mode.");
            WaitUntil(window.Dispatcher, () => best.IsEnabled, () => status.Text);
            Assert.AreEqual(-1, frames.SelectedIndex, status.Text);
            var checkpoint = ReadFrame(window, hasLearningRate: false);
            Assert.AreEqual(firstLatest.ImagePath, checkpoint.ImagePath);
            var prediction = ContourModel.Load(firstPath).PredictImage(checkpoint.ImagePath);
            Assert.AreEqual(2 + 4 * ContourData.Order, prediction.Length);
            Assert.AreEqual(ContourData.FormatFormula(prediction), checkpoint.Formula, status.Text);
            Assert.AreEqual(string.Join(",", prediction.Select(value => value.ToString("G9", CultureInfo.InvariantCulture))), checkpoint.Coefficients);
            Assert.IsTrue(checkpoint.ValidationLoss <= firstLatest.ValidationLoss);
            TestContext.WriteLine($"Reloaded first-run best checkpoint: train={checkpoint.TrainingLoss:G5}, validation={checkpoint.ValidationLoss:G5}.");
            Capture(window, screenshotDirectory.FullName, "1052x700-best.png", width, height);

            void StartAndWait()
            {
                Assert.IsTrue(train.IsEnabled, status.Text);
                Click(train);
                Assert.IsFalse(train.IsEnabled, status.Text);
                WaitUntil(window.Dispatcher, () => train.IsEnabled, () => status.Text);
                Assert.IsTrue(best.IsEnabled, status.Text);
                Assert.AreEqual((double)defaults.Epochs, progress.Value, status.Text);
                Assert.IsFalse(progress.IsIndeterminate, status.Text);
                Assert.AreEqual(frames.Items.Count - 1, frames.SelectedIndex, status.Text);
            }
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal static void WaitUntil(Dispatcher dispatcher, Func<bool> completed, Func<string> status)
    {
        if (completed()) return;
        var elapsed = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => frame.Continue = !completed() && elapsed.Elapsed < TimeSpan.FromMinutes(2);
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
        Assert.IsTrue(completed(), $"Timed out waiting for the workbench: {status()}");
    }

    private static ReplayView ReadFrame(MainWindow window, bool hasLearningRate = true)
    {
        var image = Find<Image>(window, "OriginalImage");
        Assert.IsNotNull(image.Source);
        string imagePath = (string)image.ToolTip;
        Assert.IsTrue(File.Exists(imagePath), imagePath);
        var geometry = Find<ContourPath>(window, "PredictedContour").Data;
        Assert.IsNotNull(geometry);
        Assert.IsFalse(geometry.Bounds.IsEmpty);
        var rows = Find<DataGrid>(window, "CoefficientsGrid").Items;
        Assert.AreEqual(2 + 4 * ContourData.Order, rows.Count);
        string coefficients = string.Join(",", rows.Cast<object>().Select(row => TypeDescriptor.GetProperties(row)["Value"]?.GetValue(row)));
        string formula = Find<TextBox>(window, "FormulaText").Text;
        Assert.IsFalse(string.IsNullOrWhiteSpace(formula));
        string rate = Find<TextBlock>(window, "FrameRateText").Text;
        if (hasLearningRate)
        {
            Assert.AreEqual(new TrainingSettings().LearningRate, float.Parse(rate, CultureInfo.CurrentCulture));
        }
        return new ReplayView(Find<TextBlock>(window, "PreviewTitle").Text, imagePath,
            ReadLoss("TrainingLossText"), ReadLoss("ValidationLossText"), rate,
            geometry.ToString(CultureInfo.InvariantCulture), coefficients, formula);

        double ReadLoss(string name)
        {
            double value = double.Parse(Find<TextBlock>(window, name).Text, CultureInfo.CurrentCulture);
            Assert.IsTrue(double.IsFinite(value) && value >= 0, $"Invalid {name}: {value}");
            return value;
        }
    }

    private static string GetCheckpointPath(Button best, string modelDirectory)
    {
        string path = (string)best.ToolTip;
        Assert.AreEqual(modelDirectory, Path.GetDirectoryName(path));
        Assert.IsTrue(File.Exists(path), path);
        return path;
    }

    private void Capture(MainWindow window, string directory, string name, int width, int height)
    {
        window.Dispatcher.Invoke(() => window.UpdateLayout(), DispatcherPriority.ApplicationIdle);
        Assert.AreEqual(new Size(width, height), window.RenderSize);
        var viewport = new Rect(window.RenderSize);
        foreach (string control in new[] { "TrainButton", "RunSelector", "FrameSelector", "OriginalImage", "TrainingLossText",
                     "ValidationLossText", "BestButton", "CoefficientsGrid", "FormulaText", "StatusText" })
        {
            var element = Find<FrameworkElement>(window, control);
            var bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
            Assert.IsTrue(element.IsVisible && bounds.Width > 0 && bounds.Height > 0 && viewport.Contains(bounds), $"{control}: {bounds}");
            TestContext.WriteLine($"{name}: {control} = {bounds}");
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.Combine(directory, name);
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        TestContext.AddResultFile(path);
        TestContext.WriteLine($"Screenshot ({bitmap.PixelWidth}x{bitmap.PixelHeight}, client area): {path}");
    }

    internal static T Find<T>(MainWindow window, string name) where T : FrameworkElement => (T)window.FindName(name);

    private sealed record ReplayView(string Title, string ImagePath, double TrainingLoss, double ValidationLoss,
        string Rate, string Geometry, string Coefficients, string Formula);
}
