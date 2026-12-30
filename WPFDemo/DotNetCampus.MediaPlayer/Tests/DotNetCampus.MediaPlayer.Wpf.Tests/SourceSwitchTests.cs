using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using DotNetCampus.MediaPlayer.MediaFoundation.Wpf;
using DotNetCampus.MediaPlayer.WpfFFmpeg;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass, DoNotParallelize]
public class SourceSwitchTests
{
    private readonly string _report = Path.Combine(ProjectRoot(), "artifacts", "compatibility", "switch.txt");

    private static string ProjectRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath("../..", Path.GetDirectoryName(file)!);

    private void Log(string message)
    {
        Trace.WriteLine(message);
        File.AppendAllText(_report, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
    }

    /// <summary>在真实 STA 窗口中连续替换自动播放引擎的媒体源。</summary>
    [TestMethod]
    public async Task AutomaticSourceSwitchAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_report)!);
        File.WriteAllText(_report, string.Empty);
        var directory = Path.Combine(ProjectRoot(), "Assets", "Video", "Video1");
        var files = Directory.Exists(directory) ? Directory.GetFiles(directory) : Array.Empty<string>();
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        Log($"[SourceSwitchTests][Start] Samples={files.Length}");
        if (files.Length < 2 || !Environment.UserInteractive)
        {
            Log("[SourceSwitchTests][Skip] 需要交互式桌面和至少两个样本");
            Assert.Inconclusive("需要交互式桌面和至少两个样本");
        }
        global::FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.UnhandledException += (_, e) =>
                {
                    Trace.WriteLine($"[SourceSwitchTests][Dispatcher] {e.Exception}");
                    e.Handled = true;
                    completion.TrySetException(e.Exception);
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                };
                var test = dispatcher.InvokeAsync(() => RunAsync(files)).Task.Unwrap();
                Dispatcher.Run();
                if (test.IsCompletedSuccessfully) completion.TrySetResult();
                else completion.TrySetException(test.Exception?.GetBaseException() ?? new InvalidOperationException("Dispatcher 提前退出"));
            }
            catch (Exception error)
            {
                Trace.WriteLine($"[SourceSwitchTests][Sta] {error}");
                completion.TrySetException(error);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromMinutes(3)); }
        catch (Exception error)
        {
            Log($"[SourceSwitchTests][Run] {error}");
            throw;
        }
    }

    private async Task RunAsync(string[] files)
    {
        try
        {
            using var player = new MediaPlayerControl { Engine = PlaybackEngine.Automatic, IsMuted = true };
            var window = new Window { Content = player, Width = 320, Height = 240, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                window.Show();
                await SwitchAsync(player, files);
            }
            finally { window.Close(); }
        }
        finally { Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
    }

    private async Task SwitchAsync(MediaPlayerControl player, string[] files)
    {
        var errors = new List<string>();
        string? source = null;
        string? fallbackTarget = null, fallbackSource = null;
        FrameworkElement? view = null;
        bool opened = false, confirmed = false, failed = false, switched = false;

        void Record(string operation, object detail)
        {
            var message = $"[SourceSwitchTests][{operation}] Source={source} {detail}";
            Log(message);
            errors.Add(message);
        }

        void TrackView()
        {
            view = player.Children.Count == 1 ? player.Children[0] as FrameworkElement : null;
            // 控件先转发 Opened，随后由同一视图的原始事件确认归属。
            void Confirm(object? sender, EventArgs args)
            {
                if (sender == view && opened) confirmed = true;
            }
            if (view is HwndView mf) mf.Opened += Confirm;
            else if (view is FFmpegView ffmpeg) ffmpeg.Opened += Confirm;
            else Record("TrackView", "未找到唯一播放视图");
        }

        bool Current(object? sender) => sender == player && source != null && view != null &&
            player.Children.Count == 1 && player.Children[0] == view && !failed;

        player.Opened += (sender, _) =>
        {
            if (!Current(sender) || opened) Record("Opened", "重复或过期回调");
            opened = true;
        };
        player.Ended += (sender, _) =>
        {
            if (!Current(sender) || !confirmed) Record("Ended", "过期或未打开");
        };
        player.Warning += (_, error) => Log($"[SourceSwitchTests][Warning] Source={source} {error}");
        player.Failed += (sender, error) =>
        {
            if (sender != player || source == null || failed || player.ActiveEngine != null || player.Children.Count != 0)
                Record("Failed", "过期回调或视图未释放");
            failed = true;
            Record("Failed", error);
        };
        player.Fallback += (sender, error) =>
        {
            fallbackSource = source;
            Log($"[SourceSwitchTests][Fallback] Source={source} {error}");
            if (sender != player || source == null || view is not HwndView || player.ActiveEngine != PlaybackEngine.FFmpeg)
                Record("Fallback", "回退归属错误");
            TrackView();
            if (fallbackTarget is not { } target) return;
            fallbackTarget = null;
            switched = true;
            Open(target);
        };

        void Open(string path)
        {
            source = path;
            opened = confirmed = failed = false;
            view = null;
            Log($"[SourceSwitchTests][Open] Source={path}");
            try
            {
                player.Open(path);
                if (failed) return;
                TrackView();
                player.Play();
            }
            catch (Exception error)
            {
                failed = true;
                Record("Open", error);
            }
        }

        async Task<bool> WaitForPlaybackAsync()
        {
            var timer = Stopwatch.StartNew();
            while (!failed && timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(40);
                if (opened && !confirmed)
                {
                    Record("Opened", "当前视图未确认回调");
                    return false;
                }
                if (confirmed && Current(player) && player.Position > TimeSpan.Zero)
                {
                    Log($"[SourceSwitchTests][Playing] Source={source} Engine={player.ActiveEngine} Position={player.Position}");
                    return true;
                }
            }
            if (!failed) Record("Timeout", $"Engine={player.ActiveEngine} Opened={opened} Position={player.Position}");
            return false;
        }

        void Release(bool dispose = false)
        {
            source = null;
            view = null;
            if (dispose) player.Dispose(); else player.Close();
            if (player.ActiveEngine != null || player.Children.Count != 0 || player.Position != TimeSpan.Zero || player.Duration != null)
                Record("Release", "关闭后播放状态未清空");
        }

        var playable = new List<string>();
        foreach (var file in files)
        {
            Open(file);
            if (await WaitForPlaybackAsync()) playable.Add(file);
        }
        if (fallbackSource != null && playable.FirstOrDefault(f => f != fallbackSource) is { } target)
        {
            fallbackTarget = target;
            Open(fallbackSource);
            var playing = await WaitForPlaybackAsync();
            fallbackTarget = null;
            if (!switched || !playing || source != target) Record("Switch", "回退事件换源后未播放目标媒体");
        }
        else Log("[SourceSwitchTests][Skip] 无可触发回退换源的样本");

        int rapid = 0, reopened = 0, playingSwitches = 0, index = 0;
        string Next() => playable[index++ % playable.Count];
        if (playable.Count >= 2)
        {
            for (var round = 1; round <= 5; round++)
            {
                Log($"[SourceSwitchTests][Round] Round={round}");
                for (var i = 0; i < 20; i++)
                {
                    Open(Next());
                    await Dispatcher.Yield(DispatcherPriority.Loaded);
                    if (!opened && !failed) rapid++;
                    Open(Next());
                    if (i % 2 == 0)
                    {
                        Release();
                        Open(Next());
                        reopened++;
                    }
                }
                var playing = await WaitForPlaybackAsync();
                for (var i = 0; i < 20; i++)
                {
                    Open(Next());
                    var resumed = await WaitForPlaybackAsync();
                    if (playing && resumed) playingSwitches++;
                    playing = resumed;
                }
            }
            if (rapid == 0) Log("[SourceSwitchTests][Skip] 未遇到待打开状态");
            if (playingSwitches < 100) Record("Switch", $"播放中成功换源次数不足：{playingSwitches}");
            var start = player.Position;
            await Task.Delay(300);
            if (!Current(player) || !confirmed || player.Position <= start) Record("Final", "最终播放进度未持续推进");
            Log($"[SourceSwitchTests][Final] Source={source} Start={start} Position={player.Position}");
        }
        Release(dispose: true);
        await Task.Delay(150);
        Log($"[SourceSwitchTests][Summary] Rapid={rapid} Reopened={reopened} PlayingSwitches={playingSwitches} FallbackSwitch={switched} Errors={errors.Count}");
        if (errors.Count != 0) Assert.Fail(string.Join(Environment.NewLine, errors));
    }
}
