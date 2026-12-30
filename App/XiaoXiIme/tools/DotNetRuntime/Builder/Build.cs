#:package DotNetCampus.CommandLine@4.2.0
#:include DotNetRelease.cs
#:include RuntimeBuild.cs
#:include SdkAssembly.cs
#:property PublishAot=false

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotNetCampus.Cli;
using DotNetCampus.Cli.Compiler;
using XiaoXiIme.RuntimeBuilder;

string[] command = ["build", .. args];
return await CommandLine.Parse(command)
    .AddHelpHandler()
    .AddHandler<BuildOptions>(BuildAsync)
    .RunAsync();

static async Task<int> BuildAsync(BuildOptions options)
{
    if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
    {
        Console.Error.WriteLine("[RuntimeBuilder] 请在 Windows x64 环境下运行。");
        return 1;
    }

    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += Cancel;
    try
    {
        var builder = SourceDirectory();
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Output ??
            Path.Combine(builder, "..", "..", "..", "..", "DotNetSDK")));
        var source = options.RuntimeRepository is null
            ? "https://github.com/dotnet/runtime.git"
            : Path.GetFullPath(options.RuntimeRepository);
        await RuntimeBuild.BuildAsync(builder, output, source, cancellation.Token);
        return 0;
    }
    catch (OperationCanceledException error)
    {
        if (cancellation.IsCancellationRequested) return 130;
        Console.Error.WriteLine($"[RuntimeBuilder][Download] Exception={error}");
        return 1;
    }
    catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException
        or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException
        or ArgumentException)
    {
        Console.Error.WriteLine($"[RuntimeBuilder][Build] Exception={error}");
        return 1;
    }
    finally
    {
        Console.CancelKeyPress -= Cancel;
    }

    void Cancel(object? sender, ConsoleCancelEventArgs e)
    {
        e.Cancel = true;
        cancellation.Cancel();
    }
}

static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)
    ?? throw new InvalidOperationException($"无法确定构建工具目录：{path}");

[Command("build", Description = "构建小希输入法专用的最新稳定版 NativeAOT SDK。")]
internal sealed class BuildOptions
{
    [Option("output", ValueName = "directory", Description = "输出目录，默认为产品仓库同级的 DotNetSDK。")]
    public string? Output { get; init; }

    [Option("runtime-repo", ValueName = "directory", Description = "本地 dotnet/runtime Git 仓库路径，需包含最新稳定版标签。默认从 GitHub 获取。")]
    public string? RuntimeRepository { get; init; }
}
