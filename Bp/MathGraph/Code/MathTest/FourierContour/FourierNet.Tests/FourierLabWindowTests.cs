using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FourierLab;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using EpicycleWindow = FourierEpicycles.Wpf.MainWindow;
using ProjectionWindow = FourierProjections.Wpf.MainWindow;

namespace FourierContour.Tests;

[TestClass]
public sealed class FourierLabWindowTests
{
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    [DataRow(typeof(EpicycleWindow))]
    [DataRow(typeof(ProjectionWindow))]
    public void SingleStepAdvancesThePreviewAndResetRestoresTheStart(Type entryPoint) => WithWindow(entryPoint, window =>
    {
        Point start = window.PreviewPosition;

        Click(window, "StepButton");

        Assert.AreEqual(1, window.CurrentStep);
        Assert.AreNotEqual(start, window.PreviewPosition);

        Click(window, "ResetButton");

        Assert.AreEqual((0, start), (window.CurrentStep, window.PreviewPosition));
    });

    [STATestMethod]
    [DataRow(typeof(EpicycleWindow))]
    [DataRow(typeof(ProjectionWindow))]
    public void PlaybackAdvancesThroughDispatcherTicksAndPauseHoldsTheFrame(Type entryPoint) => WithWindow(entryPoint, window =>
    {
        var play = Find<Button>(window, "PlayButton");
        object idleLabel = play.Content;
        Point start = window.PreviewPosition;

        Click(window, "PlayButton");
        Assert.AreNotEqual(idleLabel, play.Content);
        PumpUntil(() => window.CurrentStep >= 2, TimeSpan.FromSeconds(5));
        Assert.IsTrue(window.CurrentStep >= 2, "Playback never advanced through dispatcher ticks.");
        Assert.AreNotEqual(start, window.PreviewPosition);

        Click(window, "PlayButton");
        var paused = (window.CurrentStep, window.PreviewPosition);
        PumpUntil(() => window.CurrentStep != paused.CurrentStep, TimeSpan.FromMilliseconds(120));

        Assert.AreEqual(paused, (window.CurrentStep, window.PreviewPosition));
        Assert.AreEqual(idleLabel, play.Content);
    });

    [STATestMethod]
    [DataRow(typeof(EpicycleWindow))]
    [DataRow(typeof(ProjectionWindow))]
    public void LastStepClosesTheContourExactlyAndDisablesFurtherProgress(Type entryPoint) => WithWindow(entryPoint, window =>
    {
        Point start = window.PreviewPosition;
        Assert.AreEqual(360, window.CycleStepCount);

        for (int i = 1; i < window.CycleStepCount; i++)
        {
            Click(window, "StepButton");
        }
        Assert.AreEqual(window.CycleStepCount - 1, window.CurrentStep);
        Assert.AreNotEqual(start, window.PreviewPosition);
        Click(window, "StepButton");

        Assert.AreEqual((window.CycleStepCount, start), (window.CurrentStep, window.PreviewPosition));
        Assert.IsFalse(Find<Button>(window, "StepButton").IsEnabled);
        Assert.IsFalse(Find<Button>(window, "PlayButton").IsEnabled);

        Click(window, "ResetButton");
        Assert.AreEqual((0, start), (window.CurrentStep, window.PreviewPosition));
        Assert.IsTrue(Find<Button>(window, "StepButton").IsEnabled);
    });

    [STATestMethod]
    [DataRow(typeof(EpicycleWindow))]
    [DataRow(typeof(ProjectionWindow))]
    public void ApplyingAnOrderStopsPlaybackAndTogglingItRemovesAndRestoresItsContribution(Type entryPoint) =>
        WithWindow(entryPoint, window =>
        {
            Find<ComboBox>(window, "OrderSelector").SelectedItem = 4;
            var enabled = Find<CheckBox>(window, "OrderEnabledCheckBox");
            var a = Find<TextBox>(window, "CoefficientA");
            var play = Find<Button>(window, "PlayButton");
            object idleLabel = play.Content;
            enabled.IsChecked = false;
            Point withoutOrder = window.PreviewPosition;
            enabled.IsChecked = true;

            Click(window, "StepButton");
            Click(window, "PlayButton");
            a.Text = "-0.125";
            Find<TextBox>(window, "CoefficientC").Text = "0.0625";
            Click(window, "ApplyButton");

            Assert.AreEqual(0, window.CurrentStep);
            Assert.AreEqual(idleLabel, play.Content);
            Point changed = withoutOrder + new Vector(-0.125, 0.0625);
            Assert.AreEqual(changed, window.PreviewPosition);

            Click(window, "StepButton");
            enabled.IsChecked = false;
            Assert.AreEqual((0, withoutOrder), (window.CurrentStep, window.PreviewPosition));
            enabled.IsChecked = true;
            Assert.AreEqual(changed, window.PreviewPosition);
        });

    [STATestMethod]
    [DataRow(typeof(EpicycleWindow), "EpicycleView")]
    [DataRow(typeof(ProjectionWindow), "ProjectionView")]
    public void BothPlotsAndKeyControlsFitInTheWindow(Type entryPoint, string viewName) => WithWindow(entryPoint, window =>
    {
        var content = (FrameworkElement)window.Content;
        for (int i = 0; i < window.CycleStepCount / 4; i++)
        {
            Click(window, "StepButton");
        }
        window.UpdateLayout();

        var elements = Descendants(content).OfType<FrameworkElement>().ToArray();
        var left = elements.Single(element => element.GetType().Name == viewName);
        var right = elements.Single(element => element.GetType().Name == "TrajectoryView");
        Rect leftBounds = Bounds(left, content);
        Rect rightBounds = Bounds(right, content);
        Assert.IsTrue(leftBounds.Width >= 230 && leftBounds.Height >= 220, $"Decomposition area: {leftBounds}");
        Assert.IsTrue(rightBounds.Width >= 230 && rightBounds.Height >= 220, $"Trajectory area: {rightBounds}");
        Assert.IsTrue(leftBounds.Right < rightBounds.Left, "Plot areas overlap or are reversed.");
        var client = new Rect(content.RenderSize);
        foreach (FrameworkElement element in new FrameworkElement[]
        {
            left, right, Find<Button>(window, "LoadButton"), Find<Button>(window, "StepButton"),
            Find<TextBox>(window, "CoefficientD"), Find<Button>(window, "ApplyButton")
        })
        {
            Rect bounds = Bounds(element, content);
            Assert.IsTrue(element.IsVisible && bounds.Width > 0 && bounds.Height > 0 && client.Contains(bounds),
                $"{element.Name} ({element.GetType().Name}) is not fully visible: {bounds} in {client}");
        }

        // Capture the full root visual so the content margin does not clip the right and bottom edges.
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string directory = Directory.CreateTempSubdirectory("FourierLab-layout-").FullName;
        string path = Path.Combine(directory, viewName + ".png");
        using var stream = File.Create(path);
        encoder.Save(stream);
        TestContext.WriteLine($"Layout screenshot: {path}");
    });

    [STATestMethod]
    public void EpicycleConstructorUsesAnEditableCopyOfTheSuppliedCoefficients()
    {
        float[] input = FourierDecompositionTests.CreateCoefficients();
        float[] original = (float[])input.Clone();
        const string source = "Constructor snapshot";
        // Keep the test project buildable while the production overload is being implemented.
        var constructor = typeof(EpicycleWindow).GetConstructor([typeof(float[]), typeof(string)]);
        Assert.IsNotNull(constructor, "Expected the public MainWindow(float[], string) constructor.");
        var window = (EpicycleWindow)constructor.Invoke([input, source]);
        WithWindow(window, lab =>
        {
            Assert.IsTrue(Descendants(lab).OfType<TextBlock>().Any(text =>
                text.IsVisible && text.Text.Contains(source, StringComparison.Ordinal)), "The supplied source should be visible.");
            AssertTrajectory(lab, original);

            input[0] = 0.875f;
            var order = Find<ComboBox>(lab, "OrderSelector");
            order.SelectedItem = 2;
            var enabled = Find<CheckBox>(lab, "OrderEnabledCheckBox");
            enabled.IsChecked = false;
            enabled.IsChecked = true;
            AssertTrajectory(lab, original);

            float[] callerValues = (float[])input.Clone();
            original[0] = 0.125f;
            Find<TextBox>(lab, "OffsetX").Text = "0.125";
            Click(lab, "ApplyButton");

            CollectionAssert.AreEqual(callerValues, input, "Applying an edit must not write to the caller's array.");
            AssertTrajectory(lab, original);
        });
    }

    [TestMethod]
    public async Task PredictionImportReadsTheExportedCoefficientsInOrderAsync()
    {
        float[] coefficients = FourierDecompositionTests.CreateCoefficients();
        string path = WritePrediction(JsonSerializer.Serialize(new { formula = ContourData.FormatFormula(coefficients), coefficients }));

        float[] imported = await ReadPredictionAsync(path);

        CollectionAssert.AreEqual(coefficients, imported);
    }

    [TestMethod]
    [DataRow("{\"formula\":\"unused\",\"coefficients\":[0,1]}")]
    [DataRow("{\"coefficients\":[]}")]
    public async Task PredictionImportRejectsInvalidSchemaAsync(string json)
    {
        string path = WritePrediction(json);

        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => ReadPredictionAsync(path));
    }

    internal static void AssertTrajectory(LabWindow window, float[] coefficients)
    {
        Click(window, "ResetButton");
        var expected = ContourData.Decode(coefficients, window.CycleStepCount);
        AssertPosition(0);
        for (int step = 1; step <= expected.Length; step++)
        {
            Click(window, "StepButton");
            AssertPosition(step);
        }

        void AssertPosition(int step)
        {
            var (x, y) = expected[step % expected.Length];
            Assert.AreEqual((step, new Point(x, y)), (window.CurrentStep, window.PreviewPosition), $"Trajectory step {step}");
        }
    }

    private static void WithWindow(Type entryPoint, Action<LabWindow> test) =>
        WithWindow((LabWindow)Activator.CreateInstance(entryPoint)!, test);

    private static void WithWindow(LabWindow window, Action<LabWindow> test)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -10000;
        window.Top = -10000;
        try
        {
            window.Show();
            window.UpdateLayout();
            test(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static T Find<T>(LabWindow window, string name) where T : FrameworkElement
    {
        Assert.IsInstanceOfType<T>(window.FindName(name), name);
        return (T)window.FindName(name);
    }

    private static void Click(LabWindow window, string name)
    {
        var button = Find<Button>(window, name);
        Assert.IsTrue(button.IsEnabled, $"{name} is disabled.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => frame.Continue = !condition() && stopwatch.Elapsed < timeout;
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static string WritePrediction(string json)
    {
        string directory = Directory.CreateTempSubdirectory("FourierLab-import-").FullName;
        string path = Path.Combine(directory, "prediction.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static Task<float[]> ReadPredictionAsync(string path)
    {
        // Test the real reader without driving the modal native file picker.
        var reader = typeof(LabWindow).Assembly.GetType("FourierLab.PredictionFile", throwOnError: true)!;
        var read = reader.GetMethod("ReadAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (Task<float[]>)read.Invoke(null, [path, 98, CancellationToken.None])!;
    }
}
