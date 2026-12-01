using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;

namespace MathGraph.ActionDuelReplay;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string dataDirectory = Path.Combine(AppContext.BaseDirectory, "Data");
        if (e.Args is ["--self-test", ..])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Shutdown(await RunSelfTestAsync(dataDirectory, e.Args));
            return;
        }

        var window = new MainWindow(dataDirectory);
        MainWindow = window;
        window.Show();
        await window.LoadArchiveAsync();
    }

    private static async Task<int> RunSelfTestAsync(string dataDirectory, string[] args)
    {
        if (args.Length > 2 || (args.Length == 2 && string.IsNullOrWhiteSpace(args[1])))
            return 2;

        try
        {
            using var receipt = args.Length == 2
                ? new StreamWriter(new FileStream(Path.GetFullPath(args[1], AppContext.BaseDirectory), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true }
                : null;
            try
            {
                await ReplaySelfTest.RunAsync(dataDirectory);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or JsonException or XamlParseException or ArgumentException)
            {
                receipt?.WriteLine($"FAIL: {error}");
                Trace.TraceError("{0}", error);
                return 1;
            }
            receipt?.WriteLine("PASS");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or
                                    UnauthorizedAccessException or JsonException or XamlParseException or ArgumentException)
        {
            Trace.TraceError("{0}", ex);
            return 1;
        }
    }
}
