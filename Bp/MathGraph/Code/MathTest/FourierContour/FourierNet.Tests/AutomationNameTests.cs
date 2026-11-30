using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FourierContour.Wpf;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FourierContour.Tests;

[TestClass]
public sealed class AutomationNameTests
{
    [STATestMethod]
    public void ReplayItemsExposePlainTextAutomationNamesBeforeAndAfterWindowResize()
    {
        const string runTitle = "Replay test run";
        string path = NewPreviewPath();
        var window = new MainWindow(Path.GetDirectoryName(path)!)
        {
            Width = 1052,
            Height = 700,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000
        };
        try
        {
            window.Show();
            var runs = (ComboBox)window.FindName("RunSelector");
            var frames = (ComboBox)window.FindName("FrameSelector");
            var replay = Task.Run(() =>
            {
                var bitmap = CreatePreview(path);
                var coefficients = new float[2 + 4 * ContourData.Order];
                var prediction = InvokeMainWindowMethod("CreatePrediction", coefficients, bitmap.PixelWidth, bitmap.PixelHeight);
                var image = CreateMainWindowRecord("ReplayImage", path, bitmap);
                var frame = new TrainingFrame(1, 2, 0.1, 0.2, 0.001f, coefficients, path);
                return CreateMainWindowRecord("ReplayFrame", frame, image, prediction);
            }).GetAwaiter().GetResult();

            var run = CreateMainWindowRecord("TrainingRun", runTitle, Path.ChangeExtension(path, ".bin"),
                new TrainingSettings(), Path.GetDirectoryName(path)!, path);
            ((IList)Property(run, "Frames")).Add(replay);
            ((IList)runs.ItemsSource).Add(run);
            runs.SelectedIndex = 0;
            Assert.AreSame(replay, frames.Items[0]);
            string frameTitle = (string)Property(replay, "Title");

            OpenAndReadItemName(frames, frameTitle);
            Size originalSize = window.RenderSize;
            window.Width += 172;
            window.Height += 96;
            FlushLayout(window);
            Assert.AreNotEqual(originalSize, window.RenderSize);
            OpenAndReadItemName(frames, frameTitle);
            OpenAndReadItemName(runs, runTitle);

            Assert.AreEqual(frameTitle, replay.ToString());
            Assert.AreEqual(Path.GetFileName(path), Property(replay, "Image").ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void BackgroundPreviewExposesFrozenPixelsWithoutADecoderOnTheUiThread()
    {
        string path = NewPreviewPath();
        var preview = Task.Run(() => CreatePreview(path)).GetAwaiter().GetResult();

        Dispatcher.CurrentDispatcher.Invoke(() =>
        {
            Assert.IsFalse(preview is BitmapFrame);
            Assert.IsTrue(preview.IsFrozen);
            Assert.AreEqual(2, preview.PixelWidth);
            Assert.AreEqual(1, preview.PixelHeight);
            Assert.AreEqual(120, preview.DpiX, 0.05);
            Assert.AreEqual(144, preview.DpiY, 0.05);
            var pixels = new byte[8];
            preview.CopyPixels(pixels, 8, 0);
            CollectionAssert.AreEqual(PreviewPixels(), pixels);
        }, DispatcherPriority.Background);
    }

    private static void OpenAndReadItemName(ComboBox selector, string expectedName)
    {
        selector.IsDropDownOpen = true;
        try
        {
            FlushLayout(selector);
            var peer = UIElementAutomationPeer.CreatePeerForElement(selector);
            Assert.IsNotNull(peer);
            var item = peer.GetChildren()?.OfType<ItemAutomationPeer>().Single();
            Assert.IsNotNull(item);
            Assert.AreEqual(expectedName, item.GetName());
        }
        finally
        {
            selector.IsDropDownOpen = false;
            FlushLayout(selector);
        }
    }

    private static void FlushLayout(FrameworkElement element) =>
        element.Dispatcher.Invoke(element.UpdateLayout, DispatcherPriority.ApplicationIdle);

    private static object Property(object item, string name) => TypeDescriptor.GetProperties(item)[name]!.GetValue(item)!;

    private static object CreateMainWindowRecord(string name, params object[] arguments) =>
        Activator.CreateInstance(typeof(MainWindow).GetNestedType(name, BindingFlags.NonPublic)!, arguments)!;

    private static object InvokeMainWindowMethod(string name, params object[] arguments) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments)!;

    private static byte[] PreviewPixels() => [14, 29, 53, 127, 97, 83, 71, 255];

    private static string NewPreviewPath() => Path.Combine(Directory.CreateTempSubdirectory("FourierNet.Automation-").FullName, "preview.png");

    private static BitmapSource CreatePreview(string path)
    {
        var source = BitmapSource.Create(2, 1, 120, 144, PixelFormats.Bgra32, null, PreviewPixels(), 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        return (BitmapSource)InvokeMainWindowMethod("LoadPreview", path);
    }
}
