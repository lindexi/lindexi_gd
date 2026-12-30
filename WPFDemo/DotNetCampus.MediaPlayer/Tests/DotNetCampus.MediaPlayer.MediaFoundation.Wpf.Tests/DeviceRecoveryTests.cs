using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf.Tests;

[TestClass]
[DoNotParallelize]
public class DeviceRecoveryTests
{
    /// <summary>验证播放或暂停时跨 HWND 重新加载后的画面、进度和播放设置。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MovingVideoToAnotherWindowRestoresPlayback(bool paused) => RunPlayback(paused);

    /// <summary>同一次打开后连续跨窗口迁移五次，每次都必须恢复播放。</summary>
    [TestMethod]
    public void PlaybackSurvivesFiveWindowChanges() => RunPlayback(false, attempts: 5);

    /// <summary>仅模拟设备丢失异常，后续重建和媒体播放使用真实设备。</summary>
    [TestMethod]
    [DataRow("DXGI_ERROR_DEVICE_REMOVED", unchecked((int)0x887A0005))]
    [DataRow("D3DERR_DEVICELOST", unchecked((int)0x88760868))]
    [DataRow("MF_E_AUDIO_PLAYBACK_DEVICE_IN_USE", unchecked((int)0xC00D4E85))]
    public void PlaybackRecoversFromSimulatedDeviceLoss(string name, int hresult) =>
        RunPlayback(false, simulated: new COMException(name, hresult));

    private static void RunPlayback(bool paused, int attempts = 1, COMException? simulated = null)
    {
        var path = GetSample();
        if (path is null) Assert.Inconclusive("Video1/*.mp4");
        var attempt = 0;

        var stage = "Initialize";
        Exception? failure = null;
        Exception? warning = null;
        var thread = new Thread(() =>
        {
            try
            {
                try { VerifyPlayback(); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }
            catch (Exception error)
            {
                failure = failure is null ? error : new AggregateException(failure, error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(35)))
            Assert.Fail($"Stage={stage}; Attempt={attempt}; Paused={paused}; ThreadTimeout=35s");
        if (failure is not null)
            Assert.Fail($"Stage={stage}; Attempt={attempt}; Paused={paused}; Error={failure}; Warning={warning}");

        void VerifyPlayback()
        {
            using var view = new D3DImageView { ScalingMode = VideoScalingMode.PresentationSize };
            var image = (D3DImage)view.Source;
            var first = new Window { Width = 320, Height = 240, Content = view };
            var second = new Window { Width = 640, Height = 480 };
            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            DispatcherFrame? frame = null;
            var opened = 0;
            var loaded = 0;
            var unloaded = false;
            var presented = false;

            void Fail(Exception error)
            {
                failure ??= error;
                if (frame is not null) frame.Continue = false;
            }

            void Wait(string action, Func<bool> ready)
            {
                stage = action;
                while (failure is null && !ready())
                {
                    if (clock.Elapsed >= TimeSpan.FromSeconds(30))
                        throw new TimeoutException($"Loaded={loaded}; Opened={opened}; HasVideo={view.HasVideo}; Width={image.PixelWidth}; Position={view.Position}");
                    frame = new DispatcherFrame();
                    Dispatcher.PushFrame(frame);
                }
                if (failure is not null) throw new InvalidOperationException(action, failure);
            }

            view.Dispatcher.UnhandledException += (_, e) => { e.Handled = true; Fail(e.Exception); };
            view.Failed += (_, error) => Fail(error);
            view.Warning += (_, error) => warning = error;
            view.Loaded += (_, _) => loaded++;
            view.Unloaded += (_, _) => unloaded = true;
            view.Opened += (_, _) => opened++;
            view.FirstFramePresented += (_, _) => presented = true;
            timer.Tick += (_, _) => { if (frame is not null) frame.Continue = false; };
            try
            {
                timer.Start();
                first.Show();
                Wait("Loaded", () => loaded == 1);
                view.Open(path);
                Wait("Opened", () => opened > 0);
                view.Volume = 0.375;
                view.IsMuted = true;
                view.Play();
                view.PlaybackRate = 1.25;
                Wait("Playback", () => presented && view.Position.TotalSeconds >= 1 && HasPicture(image));
                while (attempt < attempts)
                {
                    attempt++;
                    RecoverAndVerify();
                }
                stage = "Close";
                view.Close();
                Assert.IsFalse(view.HasVideo);
                Assert.AreEqual(0, image.PixelWidth);
                Assert.AreEqual(1, opened);
            }
            finally
            {
                timer.Stop();
                try { second.Close(); }
                finally { first.Close(); }
            }

            void RecoverAndVerify()
            {
                var width = image.PixelWidth;
                if (paused) view.Pause();
                var before = view.Position;
                var rate = view.PlaybackRate;
                Assert.AreEqual(1.25, rate, 0.001);
                if (simulated is null)
                {
                    var original = ((HwndSource)PresentationSource.FromVisual(view)).Handle;
                    var current = Window.GetWindow(view);
                    var next = current == first ? second : first;
                    unloaded = false;
                    current.Content = null;
                    Wait("Unloaded", () => unloaded && !view.IsLoaded);
                    next.Content = view;
                    if (!next.IsVisible) next.Show();
                    Wait("Reloaded", () => loaded == attempt + 1 && view.IsLoaded);
                    Assert.AreNotEqual(original, ((HwndSource)PresentationSource.FromVisual(view)).Handle);
                }
                else
                {
                    stage = "SimulatedDeviceLoss";
                    var handler = typeof(D3DImageView).GetMethod("HandleError", BindingFlags.Instance | BindingFlags.NonPublic,
                        [typeof(Exception)]) ?? throw new MissingMethodException(nameof(D3DImageView), "HandleError");
                    handler.Invoke(view, [simulated]);
                    Wait("DetachPreviousSurface", () => image.PixelWidth == 0);
                }
                Wait("RebuiltFrame", () => view.HasVideo && image.PixelWidth > 0 &&
                    (simulated is not null || image.PixelWidth != width) && HasPicture(image));
                Assert.AreEqual(0.375, view.Volume, 0.001);
                Assert.IsTrue(view.IsMuted);
                var restoredRate = view.PlaybackRate;
                Assert.IsTrue(view.Position >= before - TimeSpan.FromMilliseconds(100), $"Before={before}; Position={view.Position}");
                if (paused)
                {
                    var hold = Stopwatch.StartNew();
                    Wait("Paused", () => hold.ElapsedMilliseconds >= 500);
                    Assert.AreEqual(before.TotalMilliseconds, view.Position.TotalMilliseconds, 100);
                    view.Play();
                }
                var resumed = view.Position;
                Wait("Progress", () => view.Position > resumed + TimeSpan.FromMilliseconds(200));
                Assert.AreEqual(1, opened);
                stage = "PlaybackRate";
                Assert.AreEqual(rate, restoredRate, 0.001);
                Assert.AreEqual(rate, view.PlaybackRate, 0.001);
            }
        }
    }

    private static bool HasPicture(D3DImage image)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawImage(image, new Rect(0, 0, 96, 54));
        var bitmap = new RenderTargetBitmap(96, 54, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new int[96 * 54];
        bitmap.CopyPixels(pixels, 96 * 4, 0);
        return pixels.Any(pixel => (pixel & 0xFFFFFF) != (pixels[0] & 0xFFFFFF));
    }

    private static string? GetSample([CallerFilePath] string source = "")
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../Assets/Video/Video1"));
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.mp4").Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
    }
}
