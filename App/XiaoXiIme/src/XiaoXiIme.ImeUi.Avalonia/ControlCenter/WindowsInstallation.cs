using System.Diagnostics;
using Microsoft.Win32;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class WindowsInstallation : IInputMethodInstallation
{
    private const string ImeFile = "XiaoXiIme.ime";

    /// <inheritdoc />
    public Task<InstallationStatus> DetectAsync() => Task.Run(Detect);

    private static InstallationStatus Detect()
    {
        if (!OperatingSystem.IsWindows()) return InstallationStatus.Unknown;
        try
        {
            return ReadRegistration();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            ControlCenterLogs.WriteError(nameof(ReadRegistration), error);
            return InstallationStatus.Unknown;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static InstallationStatus ReadRegistration()
    {
        var launcher = ImeHostActivationSettings.ReadLauncher();
        var x64 = File.Exists(Path.Combine(Environment.SystemDirectory, ImeFile));
        var x86 = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), ImeFile));
        using var layouts = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts")
            ?? throw new IOException("检测输入法安装状态时无法打开 Windows 键盘布局注册表项。");
        foreach (var id in layouts.GetSubKeyNames())
        {
            using var layout = layouts.OpenSubKey(id);
            if (string.Equals(layout?.GetValue("Ime File") as string, ImeFile, StringComparison.OrdinalIgnoreCase))
            {
                return x64 && x86 && File.Exists(launcher) ? InstallationStatus.Installed : InstallationStatus.Broken;
            }
        }

        return launcher is null && !x64 && !x86 ? InstallationStatus.Missing : InstallationStatus.Broken;
    }

    /// <inheritdoc />
    public async Task<bool> InstallAsync()
    {
        try
        {
            var launcher = Environment.ProcessPath;
            if (!OperatingSystem.IsWindows() || launcher is null || !ImeHostActivationSettings.IsLocalLauncher(launcher))
            {
                throw new InvalidOperationException($"输入法安装需要本地发行包启动器，当前进程路径：{launcher}。");
            }

            using var process = Process.Start(new ProcessStartInfo(launcher, "install")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(launcher)
            }) ?? throw new InvalidOperationException($"无法启动安装程序：{launcher}");
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
                                      or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
                                      or System.Security.SecurityException)
        {
            ControlCenterLogs.WriteError(nameof(InstallAsync), error);
            return false;
        }
    }
}
