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

        UiStartupOptions startup;
        try
        {
            startup = Startup ?? UiStartupOptions.Parse(desktop.Args ?? []);
        }
        catch (DotNetCampus.Cli.Exceptions.CommandLineException error)
        {
            StopStartup(desktop, nameof(UiStartupOptions), error);
            base.OnFrameworkInitializationCompleted();
            return;
        }

        if (ProductEntry is not null)
        {
            ProductEntry.CommandFailed += (command, error) =>
            {
                ControlCenterLogs.WriteError($"Dispatch{command}", error);
                if (command == ProductUiCommand.Exit)
                {
                    desktop.Shutdown(1);
                    return;
                }
                var action = command switch
                {
                    ProductUiCommand.Settings => LocalizedText.Current.ControlCenter.OpenSettings,
                    ProductUiCommand.About => LocalizedText.Current.ControlCenter.About,
                    _ => LocalizedText.Current.Product.Title
                };
                CreateErrorWindow(LocalizedText.Current.ControlCenter.Failed.ToString(action)).Show();
            };
        }

        if (startup.ControlCenter)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            try
            {
                var window = new ControlCenterWindow();
                desktop.MainWindow = window;
                ProductEntry?.Attach(_ =>
                {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Show();
                    window.Activate();
                }, window.Close);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException
                                          or System.Runtime.InteropServices.ExternalException or UnauthorizedAccessException)
            {
                StopStartup(desktop, nameof(ControlCenterWindow), error);
            }
        }
        else if (startup.DictionaryDebug && DictionaryStartupError is not null)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            ShowStartupError(desktop, DictionaryStartupError, startup.DebugSettingsPath ?? string.Empty);
        }
        else if (startup.DictionaryDebug)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            ProductValidationBounds.Start(desktop);
            var profile = startup.DebugSettingsPath ?? ExperienceSettingsPath ?? string.Empty;
            try
            {
                profile = startup.ResolveDebugProfile(ExperienceSettingsPath);
                if (ExperienceWindows.TryGetValue(profile, out var existing))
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
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                                              or NotSupportedException or InvalidOperationException or InvalidDataException
                                              or System.Security.SecurityException or System.Text.Json.JsonException)
            {
                ShowStartupError(desktop, exception, profile);
            }
        }
        else
        {
            StartProduct(desktop, startup);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void StopStartup(IClassicDesktopStyleApplicationLifetime desktop, string operation, Exception error)
    {
        ControlCenterLogs.WriteError(operation, error);
        // 桌面消息循环在初始化完成后才启动。
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown(1));
    }

    private void StartProduct(IClassicDesktopStyleApplicationLifetime desktop, UiStartupOptions startup)
    {
        var diagnostics = new CandidateDiagnostics();
        ImeHostService? host = null;
        ProductUiController? product = null;
        CandidateWindowPresenter? presenter = null;
        try
        {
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
            host = serve ? new ImeHostService
            (
                options, productSettingsPath: validationSettingsPath,
                userDictionaryPath: validationSettingsPath is null ? null : validationSettingsPath + ".user"
            ) : null;
            if (host is not null)
            {
                WordCreationWindow? editor = null;
                host.WordEditorRequested += () => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (editor is null)
                    {
                        editor = new WordCreationWindow { Host = host };
                        editor.Closed += (_, _) => editor = null;
                        editor.Show();
                    }
                    else
                    {
                        if (editor.WindowState == WindowState.Minimized) editor.WindowState = WindowState.Normal;
                        editor.Activate();
                    }
                });
                host.CandidateDiagnostic += diagnostics.Write;
                diagnostics.Phase("startup-ipc");
                Program.TraceStartup("Starting IPC listener");
                host.Start();
                diagnostics.Phase("ipc-ready");
                Program.TraceStartup("IPC listener started");
            }
            var controlsDemandStart = serve && options.ServerName == XiaoXiImeIpcOptions.DefaultServerName;
            if (OperatingSystem.IsWindows() && controlsDemandStart && !startup.DemandStart &&
                ImeHostActivationSettings.IsSuppressed())
            {
                ImeHostActivationSettings.SetSuppressed(false);
            }

            product = new ProductUiController(options, controlsDemandStart, diagnostics);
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

            diagnostics.Phase("startup-window");
            var window = new CandidateWindow();
            presenter = host is null
                ? new CandidateWindowPresenter(window, new XiaoXiImeIpcClient(options), statusFilePath, diagnostics)
                : new CandidateWindowPresenter(window, host, statusFilePath, diagnostics);

            desktop.MainWindow = window;
            desktop.ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            presenter.Start();
            OpenWindow(startup.Command);
            ProductEntry?.AttachAsyncHandler(async command =>
            {
                if (command == ProductUiCommand.Open) await product.ChangeVisibilityAsync(true);
                else OpenWindow(command);
            }, product.Exit);
            desktop.Exit += (_, _) => DisposeProduct();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or ArgumentException or InvalidDataException or NotSupportedException or TimeoutException
                                      or System.Runtime.InteropServices.ExternalException or System.Security.SecurityException
                                      or dotnetCampus.Ipc.Exceptions.IpcException or System.Text.Json.JsonException)
        {
            desktop.MainWindow = null;
            StopStartup(desktop, nameof(StartProduct), error);
            DisposeProduct();
        }

        void DisposeProduct()
        {
            if (presenter is null) diagnostics.Dispose();
            else presenter.Dispose();
            product?.Dispose();
            host?.Dispose();
        }
    }

    private static Window CreateErrorWindow(string message)
    {
        var close = new Button { Content = LocalizedText.Current.Product.OK };
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap });
        panel.Children.Add(close);
        var window = new Window { Title = LocalizedText.Current.Product.Title, Width = 580, Height = 240, Content = panel };
        close.Click += (_, _) => window.Close();
        return window;
    }

    private void ShowStartupError
        (IClassicDesktopStyleApplicationLifetime lifetime, Exception exception, string profile)
    {
        System.Diagnostics.Trace.TraceError($"[DictionaryDebug][Startup] Profile={profile} HResult=0x{exception.HResult:X8} Exception={exception}");
        var conflict = exception is IOException && (exception.HResult & 0xffff) is 32 or 33;
        var message = conflict ? LocalizedText.Current.Product.ExperienceWriterBusy
            : LocalizedText.Current.Product.ExperienceStartupUnavailable;
        var details = LocalizedText.Current.Product.ExperienceStartupDetails.ToString(profile, $"{exception.HResult:X8}", exception.Message);
        var window = CreateErrorWindow($"{message}\n{details}");
        window.Name = "ExperienceStartupError";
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