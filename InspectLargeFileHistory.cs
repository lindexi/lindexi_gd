using System.ComponentModel;
using System.Diagnostics;
using System.Text;

const string firstCommit = "90d1e7e82a803e6b04c98c8a4d0f06a4b3c2a03f";
string[] paths =
[
    "Bp/MathGraph/Code/MathTest/FixedEActions/FixedEActions.exe",
    "Bp/MathGraph/Code/MathTest/FixedEActions/FixedEActions.pdb",
    "Bp/MathGraph/Code/MathTest/RidgeActionDuel/RidgeActionDuel.exe",
    "Bp/MathGraph/Code/MathTest/RidgeActionDuel/RidgeActionDuel.pdb"
];

if (args.Length > 1)
{
    Console.Error.WriteLine("用法：dotnet run --file InspectLargeFileHistory.cs -- [工作树目录]");
    return 2;
}

var workingDirectory = args.Length == 1 ? args[0] : Environment.CurrentDirectory;

try
{
    var root = (await GitAsync(workingDirectory, "rev-parse", "--show-toplevel")).Output.TrimEnd('\r', '\n');
    var head = (await GitAsync(root, "rev-parse", "--verify", "HEAD^{commit}")).Output.Trim();
    var branch = await GitWithExitCodeAsync(root, ["symbolic-ref", "--quiet", "--short", "HEAD"], allowExitOne: true);
    Console.WriteLine($"仓库：{root}");
    Console.WriteLine($"HEAD：{head}（{(branch.ExitCode == 1 ? "detached HEAD" : branch.Output.Trim())}）");
    Console.WriteLine($"起点（包含）：{firstCommit}");

    var first = (await GitAsync(root, "rev-parse", "--verify", $"{firstCommit}^{{commit}}")).Output.Trim();
    await ShowAsync("包含起点的本地分支和远端跟踪分支（仅本地记录，未 fetch）", "（无）",
        "for-each-ref", $"--contains={first}", "--format=%(refname)", "refs/heads", "refs/remotes");

    var ancestry = await GitWithExitCodeAsync(root, ["merge-base", "--is-ancestor", first, head], allowExitOne: true);
    if (ancestry.ExitCode == 1)
    {
        Console.Error.WriteLine("起点不在当前 HEAD 的祖先链上。请在包含该提交的目标工作树中重新检查。");
        return 2;
    }

    var lineage = (await GitAsync(root, "rev-list", "--parents", "-n", "1", first)).Output;
    var parents = lineage.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1..];
    var range = new[] { head }.Concat(parents.Select(parent => $"^{parent}")).ToArray();

    await ShowAsync("工作树状态", "（干净）", "status", "--porcelain=v1", "--untracked-files=normal");
    await ShowAsync("候选范围内的提交数（含起点和未被其父提交覆盖的合并侧线）", "（无）",
        ["rev-list", "--count", .. range]);
    await ShowAsync("候选范围内的合并提交数", "（无）", ["rev-list", "--count", "--merges", .. range]);

    foreach (var parent in parents)
    {
        await ShowAsync($"起点的父提交 {parent} 中的目标文件（若存在，清理需检查更早历史）", "（无）",
            ["ls-tree", "-l", parent, "--", .. paths]);
    }

    await ShowAsync("起点中的目标文件（字节数）", "（无）", ["ls-tree", "-l", first, "--", .. paths]);
    await ShowAsync("当前 HEAD 中的目标文件（字节数）", "（无）", ["ls-tree", "-l", head, "--", .. paths]);
    await ShowAsync("候选范围中涉及目标路径的提交（合并提交与第一父提交比较）", "（无）",
        ["log", "--no-color", "--full-history", "--diff-merges=first-parent", "--format=%h %as %s", "--name-status", "--no-renames", .. range, "--", .. paths]);
    return 0;

    async Task ShowAsync(string title, string empty, params string[] arguments)
    {
        var output = (await GitAsync(root, arguments)).Output.TrimEnd();
        Console.WriteLine($"\n{title}：");
        Console.WriteLine(output.Length == 0 ? empty : output);
    }
}
catch (Win32Exception exception)
{
    Console.Error.WriteLine($"无法启动 Git，请检查 Git 是否已安装并可从 PATH 找到：{exception.Message}");
    return 1;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static Task<(int ExitCode, string Output)> GitAsync(string directory, params string[] arguments) =>
    GitWithExitCodeAsync(directory, arguments, allowExitOne: false);

static async Task<(int ExitCode, string Output)> GitWithExitCodeAsync(string directory, string[] arguments, bool allowExitOne)
{
    var startInfo = new ProcessStartInfo("git")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };
    startInfo.ArgumentList.Add("--no-pager");
    startInfo.ArgumentList.Add("--no-optional-locks");
    startInfo.ArgumentList.Add("--no-lazy-fetch");
    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 Git。");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await Task.WhenAll(output, error, process.WaitForExitAsync());

    if (process.ExitCode != 0 && !(allowExitOne && process.ExitCode == 1))
    {
        throw new InvalidOperationException($"git {arguments[0]} 失败（退出码 {process.ExitCode}）：{(await error).Trim()}");
    }

    return (process.ExitCode, await output);
}
