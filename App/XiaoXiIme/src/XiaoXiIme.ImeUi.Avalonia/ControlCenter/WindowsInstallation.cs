using System.Diagnostics;
using Microsoft.Win32;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class WindowsInstallation : IInputMethodInstallation
{
    private const string ImeFile = "XiaoXiIme.ime";

    /// <inheritdoc />
    public Task<InstallationStatus> DetectAsync() => Task.Run(ReadRegistration);

    private static InstallationStatus ReadRegistration()
    {
        if (!OperatingSystem.IsWindows()) return InstallationStatus.Unknown;

        var launcher = ImeHostActivationSettings.ReadLauncher();
        var x64 = File.Exists(Path.Combine(Environment.SystemDirectory, ImeFile));
        var x86 = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), ImeFile));
        const string keyboardLayouts = @"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";
        using var layouts = Registry.LocalMachine.OpenSubKey(keyboardLayouts)
            ?? throw new IOException($@"检测 {ImeFile} 时无法打开 HKLM\{keyboardLayouts}。");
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
}
