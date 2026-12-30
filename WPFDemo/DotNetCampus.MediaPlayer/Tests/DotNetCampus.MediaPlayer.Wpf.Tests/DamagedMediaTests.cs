using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using DotNetCampus.MediaPlayer.WpfFFmpeg;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass, DoNotParallelize]
public class DamagedMediaTests
{
    private enum Damage { Truncated, Middle, Header, WrongExtension, Empty, Garbage }

    private sealed record Observation(bool Started = false, bool Failed = false, bool Ended = false,
        bool PastEstimate = false, bool Timeout = false, bool Error = false)
    {
        internal bool Played => Started && !Failed && !Timeout && !Error;
    }

    /// <summary>逐项实播受损副本，并在同一控件上验证正常媒体能恢复播放。</summary>
    [TestMethod]
    public async Task AutomaticPlaybackRecoversAsync()
    {
        var root = ProjectRoot();
        var assets = Path.Combine(root, "Assets/Video/Video1");
        if (!Directory.Exists(assets)) Assert.Inconclusive($"Missing: {assets}");
        var files = Directory.GetFiles(assets).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) Assert.Inconclusive($"Empty: {assets}");
        global::FFmpeg.AutoGen.ffmpeg.RootPath = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        var directory = Directory.CreateDirectory(Path.Combine(root, "artifacts/compatibility"));
        await using var report = new StreamWriter(Path.Combine(directory.FullName, "damaged.txt")) { AutoFlush = true };
        var failures = new List<string>();
        var summary = new List<string> { "Variant Total Started NotStarted Played Failed Ended PastEstimate Timeout Recovered Errors" };
        foreach (var damage in Enum.GetValues<Damage>())
        {
            var invalid = damage is Damage.Empty or Damage.Garbage;
            var rows = new List<Observation>();
            var recovered = 0;
            foreach (var file in files.Take(invalid ? 1 : files.Length))
            {
                var name = $"{damage} {Path.GetFileName(file)}";
                var extension = invalid ? ".mp4" : Path.GetExtension(file);
                if (damage == Damage.WrongExtension)
                    extension = extension.Equals(".avi", StringComparison.OrdinalIgnoreCase) ? ".mp4" : ".avi";
                var copy = Path.Combine(directory.FullName, $"{Guid.NewGuid():N}{extension}");
                var log = new ConcurrentQueue<string>();
                var sample = new Observation();
                var recovery = new Observation();
                Trace.WriteLine($"[DamagedMediaTests][Start] {name}");
                await report.WriteLineAsync($"[DamagedMediaTests][Start] {name}");
                try
                {
                    var fraction = CreateSample(file, copy, damage, log);
                    (sample, recovery) = await PlayPairAsync(copy, file, fraction, log).WaitAsync(TimeSpan.FromSeconds(35));
                }
                catch (TimeoutException error)
                {
                    sample = sample with { Timeout = true };
                    log.Enqueue($"[DamagedMediaTests][StaTimeout] {error}");
                }
                catch (Exception error)
                {
                    sample = sample with { Error = true };
                    log.Enqueue($"[DamagedMediaTests][Exception] {error}");
                }
                finally
                {
                    try { File.Delete(copy); }
                    catch (Exception error)
                    {
                        sample = sample with { Error = true };
                        log.Enqueue($"[DamagedMediaTests][Cleanup] {error}");
                    }
                }
                rows.Add(sample);
                if (recovery.Played) recovered++;
                var handled = invalid ? sample.Failed && !sample.Started : sample.Failed || sample.Played || sample.Ended;
                var passed = handled && !sample.Timeout && !sample.Error && recovery.Played;
                foreach (var line in log) await report.WriteLineAsync(line);
                var result = $"[DamagedMediaTests][Result] {name} Played={sample.Played} Recovered={recovery.Played} Passed={passed}";
                Trace.WriteLine(result);
                await report.WriteLineAsync(result);
                if (!passed) failures.Add(name);
            }
            var past = damage == Damage.Middle ? rows.Count(r => r.PastEstimate).ToString() : "-";
            summary.Add($"{damage} {rows.Count} {rows.Count(r => r.Started)} {rows.Count(r => !r.Started)} " +
                $"{rows.Count(r => r.Played)} {rows.Count(r => r.Failed)} {rows.Count(r => r.Ended)} {past} " +
                $"{rows.Count(r => r.Timeout)} {recovered} {rows.Count(r => r.Error)}");
        }
        await report.WriteLineAsync("[DamagedMediaTests][Summary] PastEstimate: position advanced another 500 ms beyond duration * damaged end byte / length (estimate only). ");
        foreach (var line in summary) await report.WriteLineAsync(line);
        Assert.AreEqual(0, failures.Count, string.Join(", ", failures));
    }

    private static string ProjectRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath("../..", Path.GetDirectoryName(file)!);

    private static double? CreateSample(string source, string copy, Damage damage, ConcurrentQueue<string> log)
    {
        using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
        if (damage == Damage.Empty) return null;
        if (damage == Damage.Garbage)
        {
            var bytes = new byte[8192];
            new Random(42).NextBytes(bytes);
            output.Write(bytes);
            return null;
        }

        using var input = File.OpenRead(source);
        input.CopyTo(output);
        if (damage == Damage.Truncated) output.SetLength(input.Length * 3 / 4);
        if (damage is not (Damage.Middle or Damage.Header)) return null;

        var offset = damage == Damage.Middle ? Math.Min(65536, input.Length / 8) : 0;
        var length = (int)Math.Clamp(input.Length / 64, 1, 4096);
        var bytesToDamage = new byte[length];
        input.Position = output.Position = offset;
        input.ReadExactly(bytesToDamage);
        for (var i = 0; i < length; i++) bytesToDamage[i] ^= 0xff;
        output.Write(bytesToDamage);
        log.Enqueue($"[DamagedMediaTests][Corrupt] Offset={offset} Length={length} Size={input.Length}");
        return damage == Damage.Middle ? (double)output.Position / input.Length : null;
    }

    private static Task<(Observation, Observation)> PlayPairAsync(string copy, string normal, double? fraction, ConcurrentQueue<string> log)
    {
        var completion = new TaskCompletionSource<(Observation, Observation)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var sample = new Observation(Error: true);
                var recovery = new Observation(Error: true);
                var dispatcherError = false;
                dispatcher.UnhandledException += (_, e) =>
                {
                    dispatcherError = true;
                    log.Enqueue($"[DamagedMediaTests][Dispatcher] {e.Exception}");
                    e.Handled = true;
                };
                dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        using var player = new MediaPlayerControl { Engine = PlaybackEngine.Automatic, IsMuted = true };
                        var window = new Window { Content = player, Width = 320, Height = 240, ShowActivated = false, ShowInTaskbar = false };
                        try
                        {
                            window.Show();
                            sample = await ObserveAsync(player, copy, false, fraction, log);
                            recovery = await ObserveAsync(player, normal, true, null, log);
                        }
                        finally { window.Close(); }
                    }
                    catch (Exception error)
                    {
                        sample = sample with { Error = true };
                        log.Enqueue($"[DamagedMediaTests][Playback] {error}");
                    }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
                });
                Dispatcher.Run();
                if (dispatcherError) sample = sample with { Error = true };
                completion.TrySetResult((sample, recovery));
            }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static async Task<Observation> ObserveAsync(MediaPlayerControl player, string path, bool recovery, double? fraction, ConcurrentQueue<string> log)
    {
        var stage = recovery ? "Recovery" : "Damaged";
        bool frame = false, ended = false, failed = false, past = false, advanced = false;
        var position = TimeSpan.Zero;
        TimeSpan? estimate = null, beyond = null;
        var watch = Stopwatch.StartNew();
        void OnEnded(object? sender, EventArgs e) => ended = true;
        void OnFailed(object? sender, Exception error)
        {
            failed = true;
            log.Enqueue($"[DamagedMediaTests][Failed] {stage} {error}");
        }
        void OnFallback(object? sender, Exception error)
        {
            log.Enqueue($"[DamagedMediaTests][Fallback] {stage} {error}");
            beyond = null;
            if (player.Children[0] is FFmpegView view)
                view.FirstFramePresented += (_, _) => frame = true;
        }
        void OnWarning(object? sender, Exception error) => log.Enqueue($"[DamagedMediaTests][Warning] {stage} {error}");

        player.Failed += OnFailed;
        player.Ended += OnEnded;
        player.Fallback += OnFallback;
        player.Warning += OnWarning;
        try
        {
            player.Open(path);
            if (!failed) player.Play();
            var limit = TimeSpan.FromSeconds(15);
            while (!failed && !ended && watch.Elapsed < limit)
            {
                await Task.Delay(100);
                var current = player.Position;
                advanced |= current > position;
                position = current;
                if (fraction.HasValue && player.Duration is { } duration && duration > TimeSpan.Zero)
                {
                    estimate = duration * fraction.Value;
                    if (position > estimate) beyond ??= position;
                    past = position - beyond >= TimeSpan.FromMilliseconds(500);
                }
                if (position.TotalSeconds >= (recovery ? 0.5 : 2) && (estimate == null || past)) break;
            }
            var result = new Observation(frame || advanced, failed, ended, past, watch.Elapsed >= limit);
            log.Enqueue($"[DamagedMediaTests][{stage}] Engine={player.ActiveEngine} Frame={frame} Position={position} Estimate={estimate} {result}");
            return result;
        }
        catch (Exception error)
        {
            log.Enqueue($"[DamagedMediaTests][Exception] {stage} {error}");
            return new Observation(frame || advanced, failed, ended, past, Error: true);
        }
        finally
        {
            player.Failed -= OnFailed;
            player.Ended -= OnEnded;
            player.Fallback -= OnFallback;
            player.Warning -= OnWarning;
        }
    }
}
