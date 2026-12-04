using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FFmpeg.AutoGen;
using FFmpeg.Core;
using FFmpeg.Wpf;

internal static class Program
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    private static int Main(string[] args)
    {
        string report = Path.Combine(AppContext.BaseDirectory, "exception-smoke.txt");
        try
        {
            using var results = File.CreateText(report);
            if (args is ["--media"])
            {
                CheckMediaWindowLifetime(Path.Combine(AppContext.BaseDirectory, "sample.mp4"), results);
                return 0;
            }
            CheckRejectedPathTrace();
            results.WriteLine("PASS: UNC rejection is traced without exposing the path");
            CheckResolvedInputTrace();
            results.WriteLine("PASS: local input traces include file metadata, runtime version and demuxer");
            CheckReadFailure();
            results.WriteLine("PASS: native AVIO read propagates the original disposed stream exception");
            CheckSeekFailure();
            results.WriteLine("PASS: native AVIO seek propagates the original disposed stream exception");
            CheckTimerFailure();
            results.WriteLine("PASS: dispatcher tick stops playback and reports both overflow and cleanup failures");
            CheckWindowDestruction();
            results.WriteLine("PASS: HWND destruction completes before the cleanup failure is reported");
            return 0;
        }
        catch (Exception error)
        {
            File.AppendAllText(report, $"FAIL: {error}{Environment.NewLine}");
            return 1;
        }
    }

    private static void CheckRejectedPathTrace()
    {
        const string path = @"\\private-ffmpeg-smoke\share\input.wav";
        using var text = new StringWriter();
        using var listener = new TextWriterTraceListener(text);
        Trace.Listeners.Add(listener);
        try
        {
            using var playback = new AudioPlayback(path, TimeSpan.Zero);
            throw new InvalidOperationException("The UNC path was accepted.");
        }
        catch (UnsupportedLocalMediaPathException)
        {
            string messages = text.ToString();
            Require(messages.Contains("input.path: rejected reason=unc-or-device-prefix", StringComparison.Ordinal)
                && !messages.Contains("private-ffmpeg-smoke", StringComparison.Ordinal),
                "The path-rejection trace was missing or disclosed the path.");
        }
        finally { Trace.Listeners.Remove(listener); }
    }

    private static void CheckResolvedInputTrace()
    {
        using var text = new StringWriter();
        using var listener = new TextWriterTraceListener(text);
        Trace.Listeners.Add(listener);
        try
        {
            using var media = OpenWave();
            string path = GetField<FileStream>(media, "_file").Name;
            string messages = text.ToString();
            Require(messages.Contains("input.resolved: bytes=", StringComparison.Ordinal)
                && messages.Contains("native.version: source=", StringComparison.Ordinal)
                && messages.Contains(" version=" + ffmpeg.av_version_info(), StringComparison.Ordinal)
                && messages.Contains("input.probe: demuxer=wav", StringComparison.Ordinal)
                && !messages.Contains(path, StringComparison.OrdinalIgnoreCase),
                "The local-input trace was missing diagnostics or disclosed the path.");
        }
        finally { Trace.Listeners.Remove(listener); }
    }

    private static unsafe void CheckReadFailure()
    {
        using var media = OpenWave();
        GetField<FileStream>(media, "_file").Dispose();
        var read = GetField<avio_alloc_context_read_packet>(media, "_read");
        var callback = (delegate* unmanaged[Cdecl]<void*, byte*, int, int>)Marshal.GetFunctionPointerForDelegate(read);
        byte* buffer = stackalloc byte[1];
        Require(callback(null, buffer, 1) == -5, "Read did not return AVERROR(EIO).");
        var packet = ffmpeg.av_packet_alloc();
        Require(packet != null, "Could not allocate a test packet.");
        try
        {
            var argument = Pointer.Box(packet, typeof(AVPacket*));
            ExpectDisposedStream(() => Invoke(media, "ReadPacket", argument), "Read");
        }
        finally { ffmpeg.av_packet_free(&packet); }
    }

    private static unsafe void CheckSeekFailure()
    {
        using var media = OpenWave();
        GetField<FileStream>(media, "_file").Dispose();
        var seek = GetField<avio_alloc_context_seek>(media, "_seek");
        var callback = (delegate* unmanaged[Cdecl]<void*, long, int, long>)Marshal.GetFunctionPointerForDelegate(seek);
        Require(callback(null, 0, ffmpeg.AVSEEK_SIZE) == -5, "Seek did not return AVERROR(EIO).");
        ExpectDisposedStream(() => Invoke(media, "SeekFrame", 0, 0L), "Seek");
    }

    private static IDisposable OpenWave()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ffmpeg-{Guid.NewGuid():N}.wav");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            const int size = 16_000;
            writer.Write("RIFF"u8);
            writer.Write(size + 36);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8_000);
            writer.Write(16_000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(size);
            writer.Write(new byte[size]);
        }
        var type = typeof(AudioPlayback).Assembly.GetType("FFmpeg.Core.LocalMediaInput", throwOnError: true) ?? throw new InvalidOperationException();
        return (IDisposable)(Activator.CreateInstance(type, PrivateInstance, null, [path], null) ?? throw new InvalidOperationException());
    }

    private static void ExpectDisposedStream(Action action, string callback)
    {
        try { action(); }
        catch (TargetInvocationException error) when (error.InnerException is ObjectDisposedException disposed)
        {
            Require(disposed.StackTrace?.Contains($"LocalMediaInput.{callback}(", StringComparison.Ordinal) == true,
                "The original callback stack trace was not preserved.");
            return;
        }
        throw new InvalidOperationException("The callback exception was not propagated.");
    }

    private static void CheckTimerFailure()
    {
        using var player = new FFmpegPlayerControl();
        SetField(player, "_playing", true);
        SetField(player, "_clockOrigin", TimeSpan.MaxValue);
        var timer = GetField<DispatcherTimer>(player, "_timer");
        var image = GetField<Image>(player, "_softwareImage");
        image.Source = new DrawingImage();
        var descriptor = DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image));
        var cleanupFailure = new ArgumentException("Injected playback cleanup failure.");
        EventHandler onSourceChanged = (_, _) => throw cleanupFailure;
        descriptor.AddValueChanged(image, onSourceChanged);
        Exception? failure = null;
        player.Failed += (_, error) => failure = error;
        try
        {
            GetField<Stopwatch>(player, "_clock").Start();
            timer.Start();
            RunDispatcher();
        }
        finally { descriptor.RemoveValueChanged(image, onSourceChanged); }
        Require(!timer.IsEnabled && player.Position == TimeSpan.Zero, "Tick failure did not stop and reset playback.");
        Require(failure is AggregateException { InnerExceptions: [OverflowException, var cleanup] } && ReferenceEquals(cleanup, cleanupFailure),
            "Failed did not preserve the playback and cleanup exceptions.");
    }

    private static void CheckWindowDestruction()
    {
        var original = new ArgumentException("Injected HWND cleanup failure.");
        var type = typeof(FFmpegPlayerControl).Assembly.GetType("FFmpeg.Wpf.VideoHost", throwOnError: true) ?? throw new InvalidOperationException();
        Exception? failure = null;
        Action cleanup = () => throw original;
        Action<Exception> report = error => failure = error;
        using var host = (HwndHost)(Activator.CreateInstance(type, [cleanup, report]) ?? throw new InvalidOperationException());
        var window = new Window { Content = host, Width = 100, Height = 100, ShowInTaskbar = false };
        window.Show();
        nint handle = host.Handle;
        Require(handle != 0, "Host did not create a child window.");
        host.Dispose();
        Require(!IsWindow(handle) && failure == null, "HWND survived cleanup failure, or the failure was reported synchronously.");
        RunDispatcher();
        window.Close();
        Require(ReferenceEquals(original, failure), "HWND failure was not reported on the dispatcher.");
    }

    private static void CheckMediaWindowLifetime(string path, TextWriter results)
    {
        using var player = new FFmpegPlayerControl();
        var window = new Window { Content = player, Width = 320, Height = 240, ShowInTaskbar = false };
        Exception? failure = null;
        int frames = 0;
        player.Failed += (_, error) => failure = error;
        player.FirstFramePresented += (_, _) => frames++;
        window.Show();
        try
        {
            var host = GetField<HwndHost>(player, "_host");
            nint handle = host.Handle;
            Require(handle != 0, "Playback host has no child HWND.");
            player.Play(path);
            WaitForFrame(1);
            results.WriteLine($"PASS: normal MP4 first frame ({(player.IsSoftwareRendering ? "software" : "D3D11VA")})");

            window.Width = 480;
            window.Height = 320;
            player.Pause();
            RunDispatcher();
            player.Seek(TimeSpan.FromSeconds(1));
            player.Resume();
            RunDispatcher();
            Require(failure == null, $"Playback failed after resize and seek: {failure}");

            player.Stop();
            Require(host.Handle == handle, "Stop unexpectedly recreated the child HWND.");
            player.Play(path);
            WaitForFrame(2);
            results.WriteLine($"PASS: resize, seek and replay on the same HWND ({(player.IsSoftwareRendering ? "software" : "D3D11VA")})");

            Require(DestroyWindow(handle), $"Could not destroy the child HWND: {Marshal.GetLastWin32Error()}.");
            RunDispatcher();
            Require(!player.HasVideo && !player.HasAudio && player.Position == TimeSpan.Zero && failure == null,
                $"Native child destruction did not cleanly stop playback: {failure}");
            results.WriteLine("PASS: native child HWND destruction stops active playback");
        }
        finally { window.Close(); }

        void WaitForFrame(int count)
        {
            var deadline = Stopwatch.StartNew();
            while (frames < count && failure == null && deadline.Elapsed < TimeSpan.FromSeconds(10))
                RunDispatcher();
            Require(frames == count && failure == null, $"First frame {count} not presented: {failure}");
        }
    }

    private static void RunDispatcher()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    private static void Invoke(object target, string method, params object[] arguments) =>
        (target.GetType().GetMethod(method, PrivateInstance) ?? throw new MissingMethodException(method)).Invoke(target, arguments);

    private static T GetField<T>(object target, string field) =>
        (T)((target.GetType().GetField(field, PrivateInstance) ?? throw new MissingFieldException(field)).GetValue(target) ?? throw new InvalidOperationException(field));

    private static void SetField(object target, string field, object value) =>
        (target.GetType().GetField(field, PrivateInstance) ?? throw new MissingFieldException(field)).SetValue(target, value);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint handle);
}
