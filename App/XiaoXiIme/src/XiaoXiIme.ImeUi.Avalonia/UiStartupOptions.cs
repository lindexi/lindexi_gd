using DotNetCampus.Cli;
using DotNetCampus.Cli.Compiler;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeUi.Avalonia;

[Command]
internal sealed class UiStartupOptions
{
    [Option("dictionary-debug")]
    public bool DictionaryDebug { get; init; }

    [Option("debug-settings-path")]
    public string? DebugSettingsPath { get; init; }

    [Option("debug-package-path")]
    public string? DebugPackagePath { get; init; }

    [Option("serve")]
    public bool Serve { get; init; }

    [Option("restart")]
    public bool Restart { get; init; }

    [Option("demand-start")]
    public bool DemandStart { get; init; }

    [Option("settings")]
    public bool Settings { get; init; }

    [Option("about")]
    public bool About { get; init; }

    [Option("exit")]
    public bool Exit { get; init; }

    [Value(0)]
    public string? ServerName { get; init; }

    [Value(1)]
    public string? StatusFile { get; init; }

    internal bool ControlCenter { get; private init; }
    internal string InstanceIdentity => ControlCenter ? "control-center\0" : DictionaryDebug
        ? "experience\0" + ResolveDebugProfile(null).ToUpperInvariant()
        : ServerName ?? XiaoXiImeIpcOptions.DefaultServerName;
    internal ProductUiCommand Command => Exit ? ProductUiCommand.Exit : Settings ? ProductUiCommand.Settings :
        About ? ProductUiCommand.About : ProductUiCommand.Open;

    internal static UiStartupOptions Parse(string[] args)
    {
        if (args.Length == 0) return new UiStartupOptions { ControlCenter = true };
        return CommandLine.Parse(args).As<UiStartupOptions>();
    }

    internal string ResolveDebugProfile(string? defaultPath)
    {
        if (ServerName is not null || Serve || Restart || DemandStart || About)
            throw new ArgumentException("词库调试不接受正式输入法服务参数。");
        if (DebugPackagePath is not null && !Path.IsPathFullyQualified(DebugPackagePath))
            throw new ArgumentException($"词库调试包路径必须是绝对路径：{DebugPackagePath}");
        if (DebugSettingsPath is not null && !Path.IsPathFullyQualified(DebugSettingsPath))
            throw new ArgumentException($"词库调试设置路径必须是绝对路径：{DebugSettingsPath}");
        return DictionaryDebugSettings.ResolvePath(DebugSettingsPath ?? defaultPath);
    }
}
