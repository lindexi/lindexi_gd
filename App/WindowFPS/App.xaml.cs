using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Windows.Graphics.Capture;

namespace WindowFPS;

public partial class App : Application
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 0)
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow = new MainWindow();
            MainWindow.Show();
            return;
        }

        // Take the foreground snapshot before attaching to a console or creating any windows.
        var foreground = NativeMethods.GetForegroundWindow();
        NativeMethods.AttachParentConsole();
        if (e.Args is ["--help"])
        {
            Console.Out.WriteLine(FindResource("CommandUsage"));
            Shutdown(0);
            return;
        }

        var options = CaptureOptions.Parse(e.Args);
        if (options is null)
        {
            Console.Error.WriteLine(FindResource("CommandUsage"));
            Shutdown(2);
            return;
        }

        var exitCode = 1;
        try
        {
            exitCode = await RunCaptureAsync(options, options.Window ?? foreground);
        }
        catch (Exception ex) when (ex is COMException or Win32Exception or InvalidOperationException or
                                   IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError($"[App][RunCapture] WindowHandle=0x{(options.Window ?? foreground):X} OutputPath={options.OutputPath} Error={ex}");
            Console.Error.WriteLine($"{FindResource("CommandFailed")} {ex.Message}");
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    private async Task<int> RunCaptureAsync(CaptureOptions options, nint window)
    {
        if (window == 0 || !NativeMethods.IsWindow(window))
        {
            Console.Error.WriteLine(FindResource("CommandInvalidWindow"));
            return 1;
        }

        if (!GraphicsCaptureSession.IsSupported())
        {
            Console.Error.WriteLine(FindResource("CaptureUnavailable"));
            return 1;
        }

        var item = NativeMethods.CreateCaptureItem(window);
        var title = item.DisplayName;
        using var device = NativeMethods.CreateCaptureDevice();
        await using var csv = new StreamWriter(new FileStream(options.OutputPath, FileMode.CreateNew,
            FileAccess.Write, FileShare.Read, bufferSize: 4096, useAsync: true));
        await csv.WriteLineAsync("elapsed_seconds,capture_fps,status");

        var overlay = new MainWindow();
        var overlayClosed = false;
        overlay.Closed += (_, _) => overlayClosed = true;
        overlay.ShowAutomationOverlay(title);
        try
        {
            using var capture = new WindowCapture(item, device);
            var clock = Stopwatch.StartNew();
            var nextSample = options.Duration < SampleInterval ? options.Duration : SampleInterval;
            while (true)
            {
                for (var remaining = nextSample - clock.Elapsed; remaining > TimeSpan.Zero;
                     remaining = nextSample - clock.Elapsed)
                {
                    await Task.Delay((int)Math.Ceiling(remaining.TotalMilliseconds));
                }

                var elapsed = clock.Elapsed;
                var (stopped, fps) = capture.GetReading();
                var finished = elapsed >= options.Duration;
                if (stopped || finished)
                {
                    capture.Dispose();
                }

                var status = stopped ? "stopped" : fps.HasValue ? "capturing" : "no_frames";
                await csv.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"{elapsed.TotalSeconds:F3},{fps:0},{status}"));
                await csv.FlushAsync();
                if (!overlayClosed)
                {
                    overlay.RenderReading(stopped, fps, capture.FailureCode);
                }

                if (stopped)
                {
                    var message = capture.FailureCode is int code
                        ? string.Format(CultureInfo.CurrentCulture, (string)FindResource("CaptureReadFailed"), code)
                        : (string)FindResource("TargetClosed");
                    Console.Error.WriteLine(message);
                    return 1;
                }
                if (finished)
                {
                    return 0;
                }

                nextSample = TimeSpan.FromTicks(Math.Min(options.Duration.Ticks,
                    (elapsed.Ticks / SampleInterval.Ticks + 1) * SampleInterval.Ticks));
            }
        }
        finally
        {
            if (!overlayClosed)
            {
                overlay.Close();
            }
        }
    }
}
