using System.Diagnostics;
using System.IO;
using System.Windows;
using DotNetCampus.Cli;
using DotNetCampus.Cli.Exceptions;

namespace FolderSync;

public partial class App : Application
{
    private string Text(string key) => (string)FindResource(key);

    private async void StartApplication(object sender, StartupEventArgs e)
    {
        StartupOptions options;
        try
        {
            options = CommandLine.Parse(e.Args).As<StartupOptions>();
            if (options.Help)
            {
                MessageBox.Show(Text("Usage"), "FolderSync", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
            if (options.AutoSync && string.IsNullOrWhiteSpace(options.TaskFile))
            {
                ShowArgumentError(Text("MissingTask"));
                return;
            }
            Trace.WriteLine($"[FolderSync][Startup] TaskFile={options.TaskFile} AutoSync={options.AutoSync}");
            if (options.TaskFile is { } path) options.TaskFile = Path.GetFullPath(path);
        }
        catch (Exception error) when (error is CommandLineException || WorkspaceFile.IsFileError(error))
        {
            ShowArgumentError(string.Format(Text("BadArguments"), error.Message));
            return;
        }

        try
        {
            using var instance = new SingleInstance();
            if (!instance.IsPrimary)
            {
                await instance.SendAsync(options);
                Shutdown();
                return;
            }
            var window = new MainWindow(options);
            MainWindow = window;
            using var lifetime = new CancellationTokenSource();
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Closed += (_, _) => lifetime.Cancel();
            instance.Requested += window.Receive;
            window.Show();
            await instance.ListenAsync(window.InitializedWorkspace, lifetime.Token);
            Shutdown();
        }
        catch (Exception error) when (WorkspaceFile.IsFileError(error) || error is TimeoutException or WaitHandleCannotBeOpenedException or InvalidOperationException)
        {
            Trace.WriteLine($"[FolderSync][Instance] Error={error}");
            MessageBox.Show(string.Format(Text("InstanceError"), error.Message), "FolderSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    private void ShowArgumentError(string message)
    {
        MessageBox.Show($"{message}\n\n{Text("Usage")}", "FolderSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown(2);
    }
}
