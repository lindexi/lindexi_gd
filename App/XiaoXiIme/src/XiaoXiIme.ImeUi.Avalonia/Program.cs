using Avalonia;
using DotNetCampus.Cli.Exceptions;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        UiStartupOptions startup;
        try
        {
            startup = UiStartupOptions.Parse(args);
        }
        catch (CommandLineException error)
        {
            ControlCenterLogs.WriteError(nameof(UiStartupOptions), error);
            return 1;
        }

        ProductUiEntry? entry = null;
        Exception? dictionaryError = null;
        try
        {
            if (startup.DemandStart && OperatingSystem.IsWindows() && ImeHostActivationSettings.IsSuppressed()) return 0;
            TraceStartup("Acquiring UI instance");
            entry = new ProductUiEntry(startup);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException
                                      or System.Runtime.InteropServices.ExternalException or System.Security.SecurityException
                                      or WaitHandleCannotBeOpenedException or dotnetCampus.Ipc.Exceptions.IpcException
                                      or ArgumentException or NotSupportedException or InvalidOperationException or OperationCanceledException)
        {
            if (!startup.DictionaryDebug)
            {
                ControlCenterLogs.WriteError(nameof(ProductUiEntry), error);
                return 1;
            }
            dictionaryError = error;
        }

        using (entry)
        {
            if (entry is { IsOwner: false } || startup.Exit) return 0;
            TraceStartup("Initializing Avalonia");
            return Configure(AppBuilder.Configure<App>(() => new App
            {
                Startup = startup, ProductEntry = entry, DictionaryStartupError = dictionaryError
            })).StartWithClassicDesktopLifetime(args);
        }
    }

    internal static void TraceStartup(string message)
    {
        if (Environment.GetEnvironmentVariable("XIAOXIIME_STARTUP_TRACE") == "1")
        {
            Console.Error.WriteLine($"[ImeUI][Startup] {message}");
        }
    }

    public static AppBuilder BuildAvaloniaApp() => Configure(AppBuilder.Configure<App>());

    private static AppBuilder Configure(AppBuilder app)
    {
        var builder = app.UsePlatformDetect().WithInterFont().LogToTrace();
        return OperatingSystem.IsWindows()
            ? builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            : builder;
    }
}
