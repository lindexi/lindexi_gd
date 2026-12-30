using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg.Tests;

[TestClass]
public class FFmpegViewTests
{
    /// <summary>实播本地视频，验证首帧、播放推进和播放中释放。</summary>
    [STATestMethod]
    public void WhenVideoPlaysThenFirstFrameAppearsAndPositionAdvancesBeforeDispose()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Video", "视频.mp4");
        var native = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        TimeSpan? first = null;
        var position = TimeSpan.Zero;
        try
        {
            FFmpeg.AutoGen.ffmpeg.RootPath = native;
            var frame = new DispatcherFrame();
            using var view = new FFmpegView();
            var window = new Window { Content = view, Width = 480, Height = 320 };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            var elapsed = Stopwatch.StartNew();
            Exception? failure = null;
            view.Warning += (_, error) => Console.WriteLine($"[FFmpegView][Warning] {error}");
            view.Failed += (_, error) =>
            {
                failure = error;
                frame.Continue = false;
            };
            view.FirstFramePresented += (_, _) =>
            {
                first = view.Position;
                view.Play();
            };
            timer.Tick += (_, _) =>
            {
                position = view.Position;
                if (position > first || elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                    frame.Continue = false;
            };

            try
            {
                window.Show();
                view.Open(path);
                timer.Start();
                Dispatcher.PushFrame(frame);
                if (failure is not null) Assert.Fail(failure.ToString());
                Assert.IsNotNull(first, "未收到首帧");
                Assert.IsNotNull(view.Source);
                Assert.IsTrue(position > first, "播放位置未推进");
                view.Dispose();
                Assert.IsNull(view.Source);
            }
            finally
            {
                timer.Stop();
                window.Close();
            }
        }
        catch (Exception error)
        {
            Assert.Fail($"Path={path}; RootPath={native}; First={first}; Position={position}\n{error}");
        }
    }
}
