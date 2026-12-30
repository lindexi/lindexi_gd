using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeIpc;
using XiaoXiIme.ImeHost;

namespace XiaoXiIme.ImeUi.Avalonia;

public sealed partial class App : Application
{
    internal UiStartupOptions? Startup { get; init; }
    internal ProductUiEntry? ProductEntry { get; init; }
    internal Exception? DictionaryStartupError { get; init; }

    private static readonly Dictionary<string, DictionaryDebugWindow> ExperienceWindows =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Overrides the experience settings file for an embedded application instance.</summary>
    public string? ExperienceSettingsPath { get; init; }

    /// <summary>Opens a product settings session without starting a Host; dispose it when the embedding UI exits.</summary>
    public IDisposable OpenProductSettings(XiaoXiImeIpcOptions? options = null)
    {
        var product = new ProductUiController(options ?? XiaoXiImeIpcOptions.Default, controlsDemandStart: false, diagnostics: null);
        product.OpenSettings();
        return product;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var startup = Startup ?? UiStartupOptions.Parse(desktop.Args ?? []);
        if (startup.ControlCenter)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var window = new ControlCenterWindow();
            desktop.MainWindow = window;
            ProductEntry?.Attach(_ =>
            {
                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }
                window.Show();
                window.Activate();
            }, () => window.Close());
        }
        else if (startup.DictionaryDebug)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            ProductValidationBounds.Start(desktop);
            var profile = startup.DebugSettingsPath ?? ExperienceSettingsPath ?? string.Empty;
            try
            {
                profile = startup.ResolveDebugProfile(ExperienceSettingsPath);
                if (DictionaryStartupError is not null)
                {
                    ShowStartupError(desktop, DictionaryStartupError, profile);
                }
                else if (ExperienceWindows.TryGetValue(profile, out var existing))
                {
                    desktop.MainWindow = existing;
                    existing.OpenFromEntry(startup.Settings);
                }
                else
                {
                    var window = new DictionaryDebugWindow(profile, startup.Settings, startup.DebugPackagePath);
                    ExperienceWindows.Add(profile, window);
                    window.Closed += (_, _) => ExperienceWindows.Remove(profile);
                    desktop.MainWindow = window;
                    ProductEntry?.Attach(command => window.OpenFromEntry(command == ProductUiCommand.Settings),
                        () => window.Close());
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                ShowStartupError(desktop, exception, profile);
            }
        }
        else
        {
            var diagnostics = new CandidateDiagnostics();
            diagnostics.Phase("startup-settings");
            ProductValidationBounds.Start(desktop);
            var options = startup.ServerName is { } server ? new XiaoXiImeIpcOptions(server) : XiaoXiImeIpcOptions.Default;
            var serve = startup.Serve;
            var statusFilePath = startup.StatusFile ?? Environment.GetEnvironmentVariable("XIAOXIIME_UI_STATUS");
            var validationSettingsPath = Environment.GetEnvironmentVariable("XIAOXIIME_VALIDATION_PRODUCT_SETTINGS");
            if (serve)
            {
                Program.TraceStartup($"Loading engine and dictionaries; server={options.ServerName}");
            }
            diagnostics.Phase($"startup-engine serve={serve}");
            var host = serve ? new ImeHostService
            (
                options, productSettingsPath: validationSettingsPath,
                userDictionaryPath: validationSettingsPath is null ? null : validationSettingsPath + ".user"
            ) : null;
            if (host is not null)
            {
                host.CandidateDiagnostic += diagnostics.Write;
                diagnostics.Phase("startup-ipc");
                Program.TraceStartup("Starting IPC listener");
                host.Start();
                diagnostics.Phase("ipc-ready");
                Program.TraceStartup("IPC listener started");
            }
            desktop.Exit += (_, _) => host?.Dispose();
            var controlsDemandStart = serve && options.ServerName == XiaoXiImeIpcOptions.DefaultServerName;
            if (OperatingSystem.IsWindows() && controlsDemandStart && !startup.DemandStart &&
                ImeHostActivationSettings.IsSuppressed())
            {
                ImeHostActivationSettings.SetSuppressed(false);
            }

            var product = new ProductUiController(options, controlsDemandStart, diagnostics);
            desktop.Exit += (_, _) => product.Dispose();
            void OpenWindow(ProductUiCommand command)
            {
                if (command == ProductUiCommand.Settings)
                {
                    product.OpenSettings();
                }
                else if (command == ProductUiCommand.About)
                {
                    product.OpenAbout();
                }
            }

            OpenWindow(startup.Command);
            ProductEntry?.Attach(async command =>
            {
                if (command == ProductUiCommand.Open)
                {
                    await product.ChangeVisibilityAsync(true);
                }
                else
                {
                    OpenWindow(command);
                }
            }, product.Exit);

            diagnostics.Phase("startup-window");
            var window = new CandidateWindow();
            var presenter = host is null
                ? new CandidateWindowPresenter(window, new XiaoXiImeIpcClient(options), statusFilePath, diagnostics)
                : new CandidateWindowPresenter(window, host, statusFilePath, diagnostics);

            desktop.MainWindow = window;
            desktop.ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => presenter.Dispose();
            presenter.Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ShowStartupError
        (IClassicDesktopStyleApplicationLifetime lifetime, Exception exception, string profile)
    {
        System.Diagnostics.Trace.WriteLine
            ($"Experience startup: profile={profile}; HRESULT=0x{exception.HResult:X8}; {exception}");
        var conflict = exception is IOException && (exception.HResult & 0xffff) is 32 or 33;
        var close = new global::Avalonia.Controls.Button { Content = LocalizedText.Current.Product.OK };
        var panel = new global::Avalonia.Controls.StackPanel { Margin = new Thickness(24), Spacing = 16 };
        panel.Children.Add
        (
            new global::Avalonia.Controls.TextBlock
            {
                Text = (conflict
                           ? LocalizedText.Current.Product.ExperienceWriterBusy
                           : LocalizedText.Current.Product.ExperienceStartupUnavailable) + "\n" +
                       LocalizedText.Current.Product.ExperienceStartupDetails.ToString
                           (profile, $"{exception.HResult:X8}", exception.Message),
                TextWrapping = global::Avalonia.Media.TextWrapping.Wrap
            }
        );
        panel.Children.Add(close);
        var window = new global::Avalonia.Controls.Window
        {
            Name = "ExperienceStartupError", Title = LocalizedText.Current.Product.Title,
            Width = 580, Height = 240, Content = panel
        };
        close.Click += (_, _) => window.Close();
        lifetime.MainWindow = window;
        ProductEntry?.Attach
        (
            _ =>
            {
                window.Show();
                window.Activate();
            }, () => window.Close()
        );
    }
}