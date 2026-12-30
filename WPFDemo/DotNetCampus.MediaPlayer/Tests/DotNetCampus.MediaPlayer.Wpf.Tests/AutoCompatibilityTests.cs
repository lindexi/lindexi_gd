using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DotNetCampus.MediaPlayer.MediaFoundation.Wpf;
using DotNetCampus.MediaPlayer.WpfFFmpeg;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass, DoNotParallelize]
public class AutoCompatibilityTests
{
    /// <summary>逐个实播 Video1 样本，记录自动引擎选择、时钟和画面证据。</summary>
    [TestMethod]
    public async Task AutomaticPlaybackAsync()
    {
        var root = ProjectRoot();
        var assets = Path.Combine(root, "Assets/Video/Video1");
        if (!Directory.Exists(assets)) Assert.Inconclusive($"Missing: {assets}");
        var files = Directory.GetFiles(assets);
        if (files.Length == 0) Assert.Inconclusive($"Empty: {assets}");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        global::FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        var directory = Directory.CreateDirectory(Path.Combine(root, "artifacts/compatibility"));
        await using var report = new StreamWriter(Path.Combine(directory.FullName, "auto.txt"));
        var failures = new List<string>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            Trace.WriteLine($"[AutoCompatibilityTests][Start] {name}");
            var (passed, detail) = await ObserveAsync(file);
            Trace.WriteLine($"[AutoCompatibilityTests][Result] {name} {detail}");
            await report.WriteLineAsync($"{name} {detail}");
            await report.FlushAsync();
            if (!passed) failures.Add(name);
        }
        Assert.AreEqual(0, failures.Count, string.Join(", ", failures));
    }

    private static string ProjectRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath("../..", Path.GetDirectoryName(file)!);

    private static async Task<(bool Passed, string Detail)> ObserveAsync(string file)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<string>();
        var engine = "None";
        var frame = "Unknown";
        var stage = "Start";
        var position = TimeSpan.Zero;
        bool advanced = false, failed = false, ended = false, timeout = false;

        void Record(string action, Exception error)
        {
            Trace.WriteLine($"[AutoCompatibilityTests][{action}] {file} {error}");
            errors.Enqueue($"  {action}: {error}");
        }

        async Task PlayAsync()
        {
            using var player = new MediaPlayerControl { Engine = PlaybackEngine.Automatic, IsMuted = true };
            var window = new Window { Content = player, Width = 320, Height = 240, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                player.Fallback += (_, error) =>
                {
                    engine = player.ActiveEngine.ToString() ?? "None";
                    frame = "NotDetected";
                    advanced = false;
                    position = player.Position;
                    if (player.Children[0] is FFmpegView view)
                        view.FirstFramePresented += (_, _) => frame = "FirstFramePresented";
                    Record("Fallback", error);
                };
                player.Failed += (_, error) => { failed = true; Record("Failed", error); };
                player.Warning += (_, error) => Record("Warning", error);
                player.Ended += (_, _) => ended = true;
                window.Show();
                var owner = new WindowInteropHelper(window).Handle;
                byte[]? previous = null;
                var changes = 0;
                stage = "Open";
                player.Open(file);
                if (player.ActiveEngine == PlaybackEngine.MediaFoundation)
                {
                    engine = nameof(PlaybackEngine.MediaFoundation);
                    frame = "Unconfirmed(HwndClockOnly)";
                }
                player.Play();
                stage = "Observe";
                var watch = Stopwatch.StartNew();
                while (!failed)
                {
                    await Task.Delay(100);
                    if (failed) break;
                    var current = player.Position;
                    if (current > position && changes < 2 && player.Children[0] is HwndView mf)
                    {
                        var sample = SampleClient(owner, mf.Handle);
                        if (sample is not null)
                        {
                            if (previous is not null && HasChanged(previous, sample)) changes++;
                            frame = changes >= 2 ? "HwndNonBlackChanged" : "Unconfirmed(InsufficientChange)";
                            previous = sample;
                        }
                    }
                    advanced |= current > position;
                    position = current;
                    if (frame == "NotDetected" && player.Children[0] is FFmpegView { Source: not null })
                        frame = "Source";
                    if (ended || (advanced && position.TotalSeconds >= 2 && frame != "NotDetected")) break;
                    if (watch.Elapsed.TotalSeconds >= 10)
                    {
                        timeout = true;
                        break;
                    }
                }
            }
            finally
            {
                stage = "Close";
                window.Close();
            }
        }

        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.UnhandledException += (_, e) =>
                {
                    failed = true;
                    Record("Dispatcher", e.Exception);
                    e.Handled = true;
                };
                dispatcher.InvokeAsync(async () =>
                {
                    try { await PlayAsync(); }
                    catch (Exception error) { failed = true; Record("Playback", error); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
                });
                Dispatcher.Run();
                completion.TrySetResult();
            }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException error) { timeout = true; Record("StaTimeout", error); }
        catch (Exception error) { failed = true; Record("Sta", error); }

        var passed = advanced && !failed && !timeout &&
            (engine == nameof(PlaybackEngine.MediaFoundation) || frame is "FirstFramePresented" or "Source");
        var summary = $"Engine={engine} Advanced={advanced} Position={position} Frame={frame} Failed={failed} Timeout={timeout} Stage={stage}";
        return (passed, string.Join(Environment.NewLine, errors.Prepend(summary)));
    }

    private static bool HasChanged(byte[] previous, byte[] current)
    {
        var changed = 0;
        for (var i = 0; i < current.Length; i++)
            if (Math.Abs(previous[i] - current[i]) >= 20) changed++;
        return changed >= current.Length / 10;
    }

    private static byte[]? SampleClient(nint owner, nint hwnd)
    {
        // GetDC(0) 会取得桌面 DC，必须先确认是本次测试的可见子窗口。
        if (owner == 0 || hwnd == 0 || !IsChild(owner, hwnd) || !IsWindowVisible(hwnd) ||
            !GetClientRect(hwnd, out var rect) || rect.Right < 32 || rect.Bottom < 24) return null;

        var source = GetDC(hwnd);
        if (source == 0) return null;
        nint memory = 0, bitmap = 0, original = 0;
        try
        {
            memory = CreateCompatibleDC(source);
            if (memory == 0) return null;
            bitmap = CreateCompatibleBitmap(source, rect.Right, rect.Bottom);
            if (bitmap == 0) return null;
            original = SelectObject(memory, bitmap);
            if (original == 0 || !BitBlt(memory, 0, 0, rect.Right, rect.Bottom, source, 0, 0, 0x00CC0020)) return null;

            // 只保留亮度网格，排除黑帧、纯色背景和无效读数。
            var values = new byte[16 * 12];
            var bright = 0;
            for (var i = 0; i < values.Length; i++)
            {
                var x = (2 * (i % 16) + 1) * rect.Right / 32;
                var y = (2 * (i / 16) + 1) * rect.Bottom / 24;
                var color = GetPixel(memory, x, y);
                if (color == uint.MaxValue) return null;
                values[i] = (byte)(((color & 255) * 3 + ((color >> 8) & 255) * 6 + ((color >> 16) & 255)) / 10);
                if (values[i] > 24) bright++;
            }
            return bright >= values.Length / 10 && values.Max() - values.Min() >= 24 ? values : null;
        }
        finally
        {
            if (original != 0) SelectObject(memory, original);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            ReleaseDC(hwnd, source);
        }
    }

    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out System.Drawing.Rectangle rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int left, int top, uint operation);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
