using DotNetCampus.Cli;
using DotNetCampus.Cli.Compiler;
using XiaoXiIme.SandboxRunner;

Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    return await CommandLine.Parse(args.Length == 0 ? ["--help"] : args, CommandLineParsingOptions.Gnu)
        .AddHelpHandler()
        .AddHandler<DeployVmOptions>(options => VmDeployment.Run(Resolve(options.Package), Resolve(options.Output)))
        .AddHandler<CheckVmInstallOptions>(options => VmDeployment.CheckAsync(Resolve(options.Output)))
        .AddHandler<CheckNotepadInputOptions>(options => NotepadKeyboardSmoke.RunAsync(Resolve(options.Output)))
        .RunAsync();
}
catch (Exception error) when (error is DotNetCampus.Cli.Exceptions.CommandLineException
                              or IOException or UnauthorizedAccessException or ArgumentException
                              or InvalidOperationException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

static string Resolve(string path)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    return Path.GetFullPath(path, AppContext.BaseDirectory);
}

[Command("deploy-vm", Description = @"卸载旧版，清空 C:\lindexi\IME 并安装新发行包。需要管理员权限。")]
internal sealed class DeployVmOptions
{
    [Value(0, Description = "完整发行包目录。")]
    public required string Package { get; init; }

    [Value(1, Description = "部署日志目录。")]
    public required string Output { get; init; }
}

[Command("check-vm-install", Description = "检查启动器、双架构 IME 和 IPC 服务。")]
internal sealed class CheckVmInstallOptions
{
    [Value(0, Description = "检查日志目录。")]
    public required string Output { get; init; }
}

[Command("check-notepad-input", Description = "在交互式桌面验证记事本首次打开和重新打开后的输入。")]
internal sealed class CheckNotepadInputOptions
{
    [Value(0, Description = "测试文档和日志目录。")]
    public required string Output { get; init; }
}
