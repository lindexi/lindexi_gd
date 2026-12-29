using System;
using System.Windows;

namespace DllNotificationDemo;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DllMonitor? monitor;
        try
        {
            if (!DllMonitor.TryStart(out monitor, out var status))
            {
                ShowStartupError($"注册 DLL 通知失败：NTSTATUS 0x{status:X8}");
                return;
            }
        }
        catch (SystemException ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            ShowStartupError($"无法加载 DllNotificationNative.dll，请检查发布文件和进程架构。\n{ex.Message}");
            return;
        }

        base.OnStartup(e);
        MainWindow = new MainWindow(monitor);
        MainWindow.Show();
    }

    private void ShowStartupError(string message)
    {
        MessageBox.Show(message, "DLL 通知实验", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}
