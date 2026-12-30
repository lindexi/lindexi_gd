using System.Diagnostics;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class ControlCenterNavigation
{
    internal static void OpenSettings() => Start("--settings");

    internal static void OpenAbout() => Start("--about");

    internal static void OpenDictionary() => Start("--dictionary-debug");

    private static void Start(string argument)
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取当前启动程序路径。");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(App).Assembly.Location);
        }

        if (argument != "--dictionary-debug")
        {
            start.ArgumentList.Add(name.Equals("XiaoXiIme", StringComparison.OrdinalIgnoreCase) ? "ui" : "--serve");
        }
        start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"无法启动 {path}：{argument}。");
    }
}
