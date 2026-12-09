using System.ComponentModel;
using System.Diagnostics;

const string introductionCommit = "d4fd00d3e46f0d274fa1221c99ed765db7217cb0";
const string directoryName = ".coding-agent";

if (args.Length != 0)
{
    return Fail("请在目标仓库内运行：dotnet run --file RemoveCodingAgentHistory.cs（不需要参数）。", 2);
}

var workingDirectory = Directory.GetCurrentDirectory();

try
{
    var location = await ReadGitAsync(workingDirectory, "rev-parse", "--show-toplevel");
    if (location.ExitCode != 0)
    {
        return Fail($"请从要清理的 Git 工作区运行：{location.Error.Trim()}");
    }

    var repository = location.Output.TrimEnd('\r', '\n');

    var tree = await ReadGitAsync(repository, "ls-tree", "-r", "-d", "-z", "--name-only", introductionCommit);
    if (tree.ExitCode != 0)
    {
        return Fail($"无法读取提交 {introductionCommit}，请确认当前仓库包含这笔提交：{tree.Error.Trim()}");
    }

    var candidates = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
        .Where(path => path == directoryName || path.EndsWith($"/{directoryName}", StringComparison.Ordinal))
        .ToArray();
    if (candidates is not [var directory])
    {
        var matches = candidates.Length == 0 ? "无" : string.Join("、", candidates);
        return Fail($"无法在提交 {introductionCommit} 中唯一定位 {directoryName}。匹配目录：{matches}。未改写历史。");
    }

    var target = directory + "/";
    var before = await FindCommitAsync(repository, target);
    if (before.ExitCode != 0)
    {
        return Fail($"无法检查历史：{before.Error.Trim()}");
    }

    if (string.IsNullOrWhiteSpace(before.Output))
    {
        Console.WriteLine($"可达历史中未找到 {target}，没有改写。");
        return 0;
    }

    Console.WriteLine($"仓库：{repository}");
    Console.WriteLine($"{target} 出现在历史中，例如提交 {before.Output.Trim()}。");
    var scriptPath = Path.GetRelativePath(repository, Path.Combine(workingDirectory, "RemoveCodingAgentHistory.cs"))
        .Replace(Path.DirectorySeparatorChar, '/');
    var status = await ReadGitAsync(repository, "status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--ignore-submodules=none");
    if (status.ExitCode != 0)
    {
        return Fail($"无法检查工作区：{status.Error.Trim()}");
    }

    var pendingChanges = status.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
        .Where(entry => entry != $"?? {scriptPath}")
        .ToArray();
    if (pendingChanges.Length != 0)
    {
        return Fail($"原地改写前请处理以下未提交改动或未跟踪文件：{Environment.NewLine}{string.Join(Environment.NewLine, pendingChanges)}");
    }

    var worktrees = await ReadGitAsync(repository, "worktree", "list", "--porcelain", "-z");
    if (worktrees.ExitCode != 0 || worktrees.Output.Split('\0').Count(entry => entry.StartsWith("worktree ", StringComparison.Ordinal)) != 1)
    {
        return Fail($"原地改写要求仓库仅有一个工作树。{worktrees.Error.Trim()}");
    }

    var stash = await ReadGitAsync(repository, "stash", "list");
    if (stash.ExitCode != 0 || stash.Output.Length != 0)
    {
        return Fail($"改写前请先处理 Git stash 中的内容。{stash.Error.Trim()}");
    }

    Console.WriteLine("正在原地改写；git-filter-repo 会移除本地 origin 配置，不会推送。");
    using var rewrite = StartGit(repository, false, "filter-repo", "--force", "--path", target, "--invert-paths",
        "--prune-empty", "never", "--prune-degenerate", "never");
    await rewrite.WaitForExitAsync();
    if (rewrite.ExitCode != 0)
    {
        return Fail("历史改写未成功。请检查上面的 Git 输出和当前仓库状态，不要推送。", rewrite.ExitCode);
    }

    var after = await FindCommitAsync(repository, target);
    if (after.ExitCode != 0 || !string.IsNullOrWhiteSpace(after.Output))
    {
        return Fail($"改写后的历史检查未通过，请勿推送。{after.Error.Trim()}");
    }

    Console.WriteLine($"原地改写并验证完成：本地仓库的可达历史中已不含 {target}。未推送到远端。");
    return 0;
}
catch (Win32Exception ex)
{
    return Fail($"无法启动 Git：{ex.Message}");
}
catch (ArgumentException ex)
{
    return Fail($"参数无效：{ex.Message}");
}

static Task<(int ExitCode, string Output, string Error)> FindCommitAsync(string repository, string target) =>
    ReadGitAsync(repository, "log", "--all", "--full-history", "-1", "--format=%H", "--", $":(top,literal){target}");

static async Task<(int ExitCode, string Output, string Error)> ReadGitAsync(string repository, params string[] arguments)
{
    using var process = StartGit(repository, true, arguments);
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    return (process.ExitCode, await output, await error);
}

static Process StartGit(string repository, bool capture, params string[] arguments)
{
    var startInfo = new ProcessStartInfo("git")
    {
        WorkingDirectory = repository,
        UseShellExecute = false,
        RedirectStandardOutput = capture,
        RedirectStandardError = capture
    };
    startInfo.ArgumentList.Add("--no-pager");
    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    return Process.Start(startInfo) ?? throw new Win32Exception("Git 进程未启动。");
}

static int Fail(string message, int exitCode = 1)
{
    Console.Error.WriteLine(message);
    return exitCode;
}

