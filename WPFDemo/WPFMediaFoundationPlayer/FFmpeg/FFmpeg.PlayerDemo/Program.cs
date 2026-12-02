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
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return 2;
        bool probe = args is ["--probe", ..];
        if (args.Length > (probe ? 2 : 1)) return 2;
        string? source = args switch
        {
            ["--probe"] => Path.Combine(AppContext.BaseDirectory, "self-test.mp4"),
            [.., var path] => path,
            _ => null
        };

        var application = new Application();
        if (probe && source != null) return RunProbe(application, source);

        return application.Run(new MainWindow(source));
    }

    [SupportedOSPlatform("windows10.0")]
    private static int RunProbe(Application application, string source)
    {
        using var player = new FFmpegPlayerControl();
        var window = new Window { Title = Strings.Title, Width = 960, Height = 600, Content = player };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        string resultPath = Path.Combine(AppContext.BaseDirectory, "probe-result.txt");
        bool completed = false;

        void Complete(int exitCode, string result)
        {
            if (completed) return;
            completed = true;
            timeout.Stop();
            File.WriteAllText(resultPath, result);
            application.Shutdown(exitCode);
        }

        void Fail(Exception error) => Complete(1, $"FAIL {error.GetType().Name}: {error.Message}");

        timeout.Tick += (_, _) => Fail(new TimeoutException(Strings.Timeout));
        player.Failed += (_, error) => Fail(error);
        player.FirstFramePresented += (_, _) => Complete(0, "PASS x86 D3D11VA: first GPU frame submitted");
        player.PlaybackEnded += (_, _) => Fail(new InvalidOperationException(Strings.NoFrame));
        window.ContentRendered += OnProbeRendered;
        try { return application.Run(window); }
        finally { timeout.Stop(); }

        void OnProbeRendered(object? sender, EventArgs e)
        {
            window.ContentRendered -= OnProbeRendered;
            timeout.Start();
            try { player.Play(source); }
            catch (Exception error) when (MainWindow.IsPlaybackError(error)) { Fail(error); }
        }
    }
}
