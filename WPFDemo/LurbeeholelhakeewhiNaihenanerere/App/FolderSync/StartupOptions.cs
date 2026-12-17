using DotNetCampus.Cli.Compiler;

namespace FolderSync;

/// <summary>指定 FolderSync 启动时打开的任务及执行方式。</summary>
public sealed class StartupOptions
{
    [Option("task-file")]
    public string? TaskFile { get; set; }

    [Option("auto-sync")]
    public bool AutoSync { get; init; }

    [Option("help")]
    public bool Help { get; init; }
}
