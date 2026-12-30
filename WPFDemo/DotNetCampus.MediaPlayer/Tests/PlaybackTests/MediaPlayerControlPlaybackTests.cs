using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DotNetCampus.MediaPlayer.Wpf;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PlaybackTests;

[TestClass]
public class MediaPlayerControlPlaybackTests
{
    /// <summary>验证本地视频开始播放后实际播放位置推进。</summary>
    [TestMethod]
    [DataRow(PlaybackEngine.Automatic, false)]
    [DataRow(PlaybackEngine.Automatic, true)]
    [DataRow(PlaybackEngine.MediaFoundation, false)]
    [DataRow(PlaybackEngine.FFmpeg, false)]
    public void WhenLocalVideoPlaysThenPositionAdvances(PlaybackEngine engine, bool issueInvalidCommands)
    {
        var path = FindVideo();
        if (path is null || !File.Exists(path) || !Environment.UserInteractive)
        {
            Assert.Inconclusive($"Path={path}; UserInteractive={Environment.UserInteractive}");
            return;
        }

        FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        PlaybackEngine? activeEngine = null;
        var stage = "Initialize";
        Exception? failure = null;
        TimeSpan? initial = null;
        TimeSpan? position = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;

        void RunPlayback()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };

                void Fail(Exception error)
                {
                    Interlocked.CompareExchange(ref failure, error, null);
                    frame.Continue = false;
                }

                dispatcher.UnhandledException += (_, e) =>
                {
                    e.Handled = true;
                    Fail(e.Exception);
                };

                using var registration = token.Register(() => Fail(new TimeoutException("Timeout=30s")));
                using var player = new MediaPlayerControl { Engine = engine };
                var window = new Window { Width = 480, Height = 320 };
                try
                {
                    player.Failed += (_, error) => Fail(error);
                    player.Warning += (_, error) => Trace.WriteLine($"[PlaybackTests][Warning] {error}");
                    player.Loaded += (_, _) =>
                    {
                        stage = "Open";
                        player.Open(path);
                    };
                    player.Opened += (_, _) =>
                    {
                        stage = "Play";
                        activeEngine = player.ActiveEngine;
                        initial = player.Position;
                        player.Play();
                        if (issueInvalidCommands)
                        {
                            player.Open(" ");
                            player.PlaybackRate = double.NaN;
                            player.Volume = double.PositiveInfinity;
                        }
                        stage = "Position";
                        timer.Start();
                    };
                    timer.Tick += (_, _) =>
                    {
                        position = player.Position;
                        if (position > initial)
                            frame.Continue = false;
                    };

                    stage = "Show";
                    window.Content = player;
                    window.Show();
                    Dispatcher.PushFrame(frame);
                }
                finally
                {
                    timer.Stop();
                    window.Close();
                }
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        }

        void Run()
        {
            try
            {
                RunPlayback();
            }
            catch (Exception error)
            {
                failure = failure is null ? error : new AggregateException(failure, error);
            }
        }

        var thread = new Thread(Run) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(35)))
            Assert.Fail($"Path={path}; Stage={Volatile.Read(ref stage)}; ThreadTimeout=35s");

        if (failure is not null || !(position > initial))
            Assert.Fail($"Path={path}; Stage={stage}; Initial={initial}; Position={position}; Exception={failure}");
        if (engine != PlaybackEngine.Automatic) Assert.AreEqual(engine, activeEngine);
    }

    private static string? FindVideo()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "Assets", "Video");
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).FirstOrDefault(file =>
                Path.GetExtension(file).ToLowerInvariant() is ".mp4" or ".wmv" or ".avi" or ".mov" or ".m4v" or ".mkv" or ".webm")
            : null;
    }
}
