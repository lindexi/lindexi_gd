using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg.Tests;

[TestClass, DoNotParallelize]
public class VideoCompatibilityTests
{
    private static string Root([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../.."));

    private static string Report => Path.Combine(Root(), "artifacts/compatibility/ffmpeg.txt");

    /// <summary>直接枚举源码仓库中的全部样本。</summary>
    public static IEnumerable<object[]> Videos
    {
        get
        {
            var directory = Path.Combine(Root(), "Assets", "Video", "Video1");
            var files = Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order()
                : Enumerable.Empty<string>();
            return files.DefaultIfEmpty(string.Empty).Select(path => new object[] { path });
        }
    }

    /// <summary>每轮测试单独记录结果。</summary>
    [ClassInitialize]
    public static void Initialize(TestContext context)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Report)!);
        File.WriteAllText(Report, string.Empty);
    }

    /// <summary>确认实际呈现首帧，随后更新画面或自然结束。</summary>
    [STATestMethod, DynamicData(nameof(Videos)), Timeout(20000)]
    public void WhenVideoPlaysThenFramesAdvanceOrPlaybackEnds(string path)
    {
        if (string.IsNullOrEmpty(path)) Assert.Inconclusive("Assets/Video/Video1 目录不存在或没有样本。");

        var elapsed = Stopwatch.StartNew();
        var first = false;
        bool? hardware = null;
        var advanced = false;
        var ended = false;
        var messages = new List<string>();
        try
        {
            FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            using var view = new FFmpegView();
            var window = new Window { Content = view, Width = 480, Height = 320 };
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            Exception? failure = null;
            view.Warning += (_, error) => messages.Add($"Warning: {error}");
            view.Failed += (_, error) => { failure = error; frame.Continue = false; };
            view.Ended += (_, _) => { ended = true; frame.Continue = false; };
            view.FirstFramePresented += (_, _) =>
            {
                if (view.Source is not WriteableBitmap bitmap) return;
                first = true;
                hardware = view.IsHardwareDecoding;
                bitmap.Changed += (_, _) => { advanced = true; frame.Continue = false; };
            };
            timer.Tick += (_, _) => { failure = new TimeoutException(path); frame.Continue = false; };
            try
            {
                window.Show();
                timer.Start();
                view.Open(path);
                view.Play();
                Dispatcher.PushFrame(frame);
                if (failure != null) throw failure;
                Assert.IsTrue(first && (advanced || ended), $"First={first}; Advanced={advanced}; Ended={ended}");
            }
            finally
            {
                timer.Stop();
                window.Close();
            }
        }
        catch (Exception error)
        {
            messages.Add($"Error: {error}");
            throw;
        }
        finally
        {
            messages.Insert(0, $"{path} | First={first} | Advanced={advanced} | Ended={ended} | IsHardwareDecoding={hardware?.ToString() ?? "Unknown"} | {elapsed.ElapsedMilliseconds} ms");
            File.AppendAllLines(Report, messages);
        }
    }
}
