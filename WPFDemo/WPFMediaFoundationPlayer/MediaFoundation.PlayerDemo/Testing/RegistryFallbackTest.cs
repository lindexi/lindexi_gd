#if MF_REGISTRY_TEST
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MediaFoundation.Core;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Player = MediaFoundation.Controls.MediaPlayer;

namespace MediaFoundation.PlayerDemo;

internal static class RegistryFallbackTest
{
    internal static async Task<int> RunAsync(string mode, string path)
    {
        using var writer = new StreamWriter(Path.Combine(AppContext.BaseDirectory, $"registry-{mode}.log")) { AutoFlush
 = true };
        void Log(string message) => writer.WriteLine($"{DateTime.UtcNow:O} {message}");
        try
        {
            switch (mode)
            {
                case "controller":
                    await RunChildAsync("baseline");
                    await RunChildAsync("altered");
                    await RunChildAsync("restored");
                    break;
                case "baseline":
                case "restored":
                case "altered":
                    await ProbeAsync(path, mode == "altered", Log);
                    break;
                default:
                    throw new ArgumentException(nameof(mode));
            }
            Log("PASS");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
                                      TimeoutException or System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception)
        {
            Log($"FAIL {error}");
            return 1;
        }

        async Task RunChildAsync(string childMode)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "--registry-fallback-test", childMode, path }) start.ArgumentList.Add(arg);
            using var child = Process.Start(start) ?? throw new InvalidOperationException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                throw new TimeoutException(childMode);
            }
            Log($"child={childMode} exit={child.ExitCode}");
            if (child.ExitCode != 0) throw new InvalidOperationException($"Child failed: {childMode}");
        }
    }

    internal static unsafe void DisableMp4Discovery()
    {
        IMFPluginControl* control = null;
        PInvoke.MFGetPluginControl(&control).ThrowOnFailure();
        try
        {
            Guid handler = new("271C3902-6095-4C45-A22F-20091816EE9E");
            control->SetDisabled(1u, &handler, true);
        }
        finally { control->Release(); }
    }

    private static async Task ProbeAsync(string path, bool altered, Action<string> log)
    {
        PInvoke.MFStartup(PInvoke.MF_VERSION, 0).ThrowOnFailure();
        try
        {
            if (altered)
            {
                DisableMp4Discovery();
                log("MP4 discovery blocked for this process only; COM registration unchanged");
            }
            await ProbePlaybackAsync(path, altered, log);
        }
        finally { PInvoke.MFShutdown(); }
    }

    private static async Task ProbePlaybackAsync(string path, bool altered, Action<string> log)
    {
        var source = new Uri(path);
        string result = await MediaProbe.RunAsync(source, CancellationToken.None, "byte-stream-mime");
        log(result);
        bool resolved = result.Contains("MF streams=", StringComparison.Ordinal);
        if (resolved == altered) throw new InvalidOperationException($"Unexpected generic resolver result: opened={resolved}");
        if (!altered) return;

        using var messages = new StringWriter();
        using var listener = new TextWriterTraceListener(TextWriter.Synchronized(messages));
        Trace.Listeners.Add(listener);
        try
        {
            using var player = new Player();
            var window = new Window { Width = 640, Height = 360, Content = new ContentControl { Content =
 player.VideoView } };
            Exception? failure = null;
            player.Failed += (_, e) => failure = e.Error;
            try
            {
                window.Show();
                using var audio = new LoopbackProbe();
                player.Open(source);
                player.Play();
                await WaitAsync(() =>
                {
                    audio.Poll();
                    return player.Position.TotalSeconds > 0.6 && audio.Rms > 0.0001 &&
                           messages.ToString().Contains("first-frame copied GPU-complete", StringComparison.Ordinal);
                });
                string evidence = messages.ToString();
                if (!evidence.Contains("openPath=ByteStream outcome=failed", StringComparison.Ordinal) ||
                    !evidence.Contains("openPath=LocalPath outcome=failed", StringComparison.Ordinal) ||
                    !evidence.Contains("openPath=DirectMp4 outcome=opened", StringComparison.Ordinal) ||
                    evidence.Contains("openPath=MediaEngine session-created", StringComparison.Ordinal))
                    throw new InvalidOperationException("Direct MP4 did not take over after the first two paths failed.");
                log($"output video=GPU-complete audioSamples={audio.Samples} audioRms={audio.Rms:F6}");
                player.Pause();
                await WaitAsync(() => player.State == PlaybackState.Paused);
                player.Seek(TimeSpan.FromSeconds(3));
                await WaitAsync(() => Math.Abs(player.Position.TotalSeconds - 3) < 0.5);
                log("pause and seek passed");
            }
            finally { window.Close(); }

            async Task WaitAsync(Func<bool> condition)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!condition())
                {
                    if (failure != null) throw new InvalidOperationException("Player reported failure.", failure);
                    if (deadline.IsCancellationRequested) throw new TimeoutException("Playback evidence not observed.");
                    await Task.Delay(25);
                }
            }
        }
        finally
        {
            Trace.Listeners.Remove(listener);
            log(messages.ToString());
        }
    }
}
#endif