using System.Windows;

namespace DllNotificationDemo;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (!DllMonitor.TryStart(out var monitor, out var status))
        {
            MessageBox.Show($"注册 DLL 通知失败：NTSTATUS 0x{status:X8}", "DLL 通知实验", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        base.OnStartup(e);
        MainWindow = new MainWindow(monitor);
        MainWindow.Show();
    }
}
