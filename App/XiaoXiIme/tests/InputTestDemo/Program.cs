using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace InputTestDemo;

internal sealed class Program : Application
{
    [STAThread]
    private static int Main(string[] args) => AppBuilder.Configure<Program>().UsePlatformDetect()
        .StartWithClassicDesktopLifetime(args);

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var editor = new TextBox { Margin = new Thickness(16), FontSize = 26, AcceptsReturn = true };
            var window = new Window { Title = nameof(InputTestDemo), Width = 680, Height = 260, Content = editor };
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                editor.Focus();
                if (desktop.Args is ["--sandbox"])
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    window.Closed += OnClosed;
                    var result = await SandboxProbe.RunAsync(window, editor, timeout.Token);
                    window.Closed -= OnClosed;
                    desktop.Shutdown(result);
                    void OnClosed(object? sender, EventArgs e) => timeout.Cancel();
                }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
