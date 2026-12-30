using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf.Tests;

[TestClass]
public class PlaybackTests
{
    /// <summary>验证 MFPlay HWND 播放位置推进。</summary>
    [TestMethod]
    public void MfPlayAdvancesPosition() => RunPlayback(useMfPlay: true);

    /// <summary>验证 D3DImage 呈现首帧时具有视频尺寸。</summary>
    [TestMethod]
    public void D3DImagePresentsFirstVideoFrame() => RunPlayback(useMfPlay: false);

    private static void RunPlayback(bool useMfPlay, [CallerFilePath] string source = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../Assets/Video/视频.mp4"));
        if (!File.Exists(path))
            Assert.Inconclusive($"Path={path}");

        var stage = "Initialize";
        var passed = false;
        Exception? failure = null;
        Exception? warning = null;

        void Play()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var clock = Stopwatch.StartNew();
            var window = new Window { Width = 480, Height = 320 };

            void Fail(object? sender, Exception error)
            {
                failure ??= error;
                frame.Continue = false;
            }

            void Warn(object? sender, Exception error)
            {
                warning = error;
                Trace.WriteLine($"[PlaybackTests][Warning] {error}");
            }

            dispatcher.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                Fail(dispatcher, e.Exception);
            };
            timer.Tick += (_, _) =>
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(30))
                    Fail(timer, new TimeoutException($"Elapsed={clock.Elapsed}"));
            };

            try
            {
                if (useMfPlay)
                {
                    var view = new HwndView { PlaybackEngine = HwndPlaybackEngine.MfPlay };
                    window.Content = view;
                    view.Failed += Fail;
                    view.Warning += Warn;
                    view.Loaded += (_, _) => { stage = "Open"; view.Open(path); };
                    view.Opened += (_, _) =>
                    {
                        stage = "Play";
                        var initial = view.Position;
                        view.Play();
                        timer.Tick += (_, _) =>
                        {
                            var position = view.Position;
                            stage = $"Position Initial={initial} Position={position}";
                            if (position <= initial) return;
                            passed = true;
                            frame.Continue = false;
                        };
                    };
                }
                else
                {
                    var view = new D3DImageView();
                    window.Content = view;
                    view.Failed += Fail;
                    view.Warning += Warn;
                    view.Loaded += (_, _) => { stage = "Open"; view.Open(path); };
                    view.Opened += (_, _) =>
                    {
                        stage = "Play";
                        view.Play();
                        stage = $"Rendering HasVideo={view.HasVideo}";
                    };
                    view.FirstFramePresented += (_, _) =>
                    {
                        passed = view.HasVideo;
                        stage = $"FirstFramePresented HasVideo={passed}";
                        frame.Continue = false;
                    };
                }

                stage = "Show";
                timer.Start();
                window.Show();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                timer.Stop();
                using var view = window.Content as IDisposable;
                window.Close();
            }
        }

        var thread = new Thread(() =>
        {
            try
            {
                try { Play(); }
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
            Assert.Fail($"Path={path}; Stage={stage}; ThreadTimeout=35s; Warning={warning}");
        if (!passed || failure is not null)
            Assert.Fail($"Path={path}; Stage={stage}; HResult=0x{failure?.HResult:X8}; Error={failure}; Warning={warning}");
    }
}
