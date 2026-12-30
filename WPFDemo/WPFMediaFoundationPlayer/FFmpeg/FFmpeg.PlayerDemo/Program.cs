using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Threading;
using FFmpeg.Wpf;

namespace FFmpeg.PlayerDemo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool probe = false;
        int exitCode = 1;
        try
        {
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            ManagedDiagnostics.Start();
            if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            {
                ManagedDiagnostics.Write("App.UnsupportedOS");
                return exitCode = 2;
            }

            return exitCode = Run(args, ref probe);
        }
        catch (Exception error)
        {
            ManagedDiagnostics.Record("Main", error);
            if (!probe) ShowFatalError();
            return exitCode;
        }
        finally { ManagedDiagnostics.Stop(exitCode); }
    }

    [SupportedOSPlatform("windows10.0")]
    private static int Run(string[] args, ref bool probe)
    {
        if (args is ["--ui-language=zh-Hans", ..])
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
            args = args[1..];
        }
        else if (args.Length > 0 && args[0].StartsWith("--ui-language=", StringComparison.Ordinal)) return 2;

        Strings.SetCurrent(CultureInfo.CurrentUICulture.Name);
        probe = args is ["--probe", ..];
        if (args.Length > (probe ? 2 : 1)) return 2;
        string? source = args switch
        {
            ["--probe"] => Path.Combine(AppContext.BaseDirectory, "self-test.mp4"),
            [.., var path] => path,
            _ => null
        };

        ManagedDiagnostics.Write($"App.Run probe={probe} startupSource={source != null} uiCulture={CultureInfo.CurrentUICulture.Name}");
        if (source != null) ManagedDiagnostics.RegisterSource(source);

        var application = new Application();
        bool dispatcherFailed = false;
        application.DispatcherUnhandledException += (_, e) =>
        {
            ManagedDiagnostics.Record("Dispatcher.Unhandled", e.Exception);
            if (dispatcherFailed || application.Dispatcher.HasShutdownStarted) return;

            // Unknown UI state: handle this dispatch only to allow WPF to shut down, not to resume playback.
            dispatcherFailed = true;
            try
            {
                application.Shutdown(1);
                e.Handled = true;
            }
            catch (Exception error)
            {
                ManagedDiagnostics.Record("Dispatcher.Shutdown", error);
            }
        };

        if (probe && source != null) return RunProbe(application, source);

        int exitCode = application.Run(new MainWindow(source));
        if (!dispatcherFailed) return exitCode;
        ShowFatalError();
        return 1;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
            ManagedDiagnostics.Record("AppDomain.Unhandled", error, $"terminating={e.IsTerminating}");
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        ManagedDiagnostics.Record("TaskScheduler.Unobserved", e.Exception);
        e.SetObserved();
    }

    private static void ShowFatalError()
    {
        try
        {
            MessageBox.Show(Strings.Current.ApplicationFailed, Strings.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception error)
        {
            ManagedDiagnostics.Record("Main.ErrorDialog", error);
        }
    }

    [SupportedOSPlatform("windows10.0")]
    private static int RunProbe(Application application, string source)
    {
        using var player = new FFmpegPlayerControl();
        var window = new Window { Title = Strings.Title, Width = 960, Height = 600, Content = player };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        var elapsed = new Stopwatch();
        string? videoResult = null;
        string resultPath = Path.Combine(AppContext.BaseDirectory, "probe-result.txt");
        bool completed = false;

        void Complete(int exitCode, string result)
        {
            if (completed) return;
            completed = true;
            timer.Stop();
            ManagedDiagnostics.Write($"Probe.Complete exitCode={exitCode}");
            File.WriteAllText(resultPath, result);
            application.Shutdown(exitCode);
        }

        void Fail(Exception error)
        {
            ManagedDiagnostics.Record("Probe.Playback", error);
            // Keep the developer probe report protocol separate from persisted diagnostics and Feedback.
            var reasons = error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : [error];
            string details = string.Join("; ", reasons.Select(reason => $"{reason.GetType().Name}: {reason.Message}").Distinct());
            Complete(1, ManagedDiagnostics.Sanitize($"FAIL {details}"));
        }

        void CheckPlayback(bool ended = false)
        {
            if ((!player.HasVideo || videoResult != null) && (!player.HasAudio || player.Position > TimeSpan.Zero))
            {
                string result = videoResult ?? "PASS x86 audio-only: WASAPI playback advanced";
                Complete(0, $"{result}{Environment.NewLine}video={player.HasVideo} audio={player.HasAudio}");
            }
            else if (ended) Fail(new InvalidOperationException(Strings.NoFrame));
            else if (elapsed.Elapsed >= TimeSpan.FromSeconds(15)) Fail(new TimeoutException(Strings.Timeout));
        }

        timer.Tick += (_, _) => CheckPlayback();
        player.Failed += (_, error) => Fail(error);
        player.FirstFramePresented += (_, _) =>
        {
            ManagedDiagnostics.Write($"Probe.FirstFrame renderer={(player.IsSoftwareRendering ? "software/WPF" : "D3D11VA/DXGI")}");
            videoResult = player.IsSoftwareRendering ? "PASS x86 software: first WPF video frame submitted"
                : "PASS x86 D3D11VA: first GPU frame submitted";
            CheckPlayback();
        };
        player.PlaybackEnded += (_, _) => CheckPlayback(ended: true);
        window.ContentRendered += OnProbeRendered;
        try { return application.Run(window); }
        finally { timer.Stop(); }

        void OnProbeRendered(object? sender, EventArgs e)
        {
            window.ContentRendered -= OnProbeRendered;
            elapsed.Start();
            timer.Start();
            try
            {
                ManagedDiagnostics.Write($"Probe.Open source={ManagedDiagnostics.RegisterSource(source)}");
                player.Play(source);
                ManagedDiagnostics.Write($"Probe.Opened video={player.HasVideo} audio={player.HasAudio} duration={player.Duration:c}");
            }
            catch (Exception error) when (MainWindow.IsPlaybackError(error)) { Fail(error); }
        }
    }
}
