using System.ComponentModel;
using System.Diagnostics;
using System.Text;

const string target = "WPFDemo/.coding-agent";

if (args.Length != 0)
{
    Console.Error.WriteLine("用法：dotnet run --file RemoveCodingAgentHistory.cs");
    return 2;
}

try
{
    var repository = (await RunGitAsync(Directory.GetCurrentDirectory(), ["rev-parse", "--show-toplevel"])).TrimEnd('\r', '\n');
    var branch = (await RunGitAsync(repository, ["symbolic-ref", "--quiet", "HEAD"])).Trim();
    if (!branch.StartsWith("refs/heads/", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("请检出要清理的本地分支。");
    }

    var tip = (await RunGitAsync(repository, ["rev-parse", "--verify", branch])).Trim();
    var changes = await RunGitAsync(repository, ["log", "--full-history", "--format=%H", tip, "--", $":(top,literal){target}/"]);
    if (string.IsNullOrWhiteSpace(changes))
    {
        Console.WriteLine($"当前分支 {branch} 的历史中没有 {target}/，未改写。");
        return 0;
    }

    Console.WriteLine($"清理 {repository} 的当前分支 {branch}：{target}/");
    var touched = Lines(changes).ToHashSet(StringComparer.Ordinal);
    Console.WriteLine("正在按拓扑顺序读取当前分支的提交列表。");
    var history = await RunGitAsync(repository, ["log", "--topo-order", "--reverse", "--format=%H %T %P", tip]);
    var rewritten = new Dictionary<string, string>(StringComparer.Ordinal);
    var trees = new Dictionary<string, string>(StringComparer.Ordinal);
    var directories = new Dictionary<string, string?>(StringComparer.Ordinal);
    var commits = Lines(history);
    var lastProgress = Stopwatch.StartNew();
    Console.WriteLine($"已读取 {commits.Length} 个提交，开始重建受影响的历史。");
    for (var i = 0; i < commits.Length; i++)
    {
        if (lastProgress.Elapsed >= TimeSpan.FromSeconds(2))
        {
            Console.WriteLine($"已检查 {i}/{commits.Length} 个提交，已重写 {rewritten.Count} 个。");
            lastProgress.Restart();
        }

        var fields = commits[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var commit = fields[0];
        var tree = fields[1];
        var parents = fields[2..];
        var newParents = parents.Select(parent => rewritten.GetValueOrDefault(parent, parent)).ToArray();
        var parentsChanged = !parents.SequenceEqual(newParents);
        if (!touched.Contains(commit) && !parentsChanged)
        {
            continue;
        }

        if (!trees.TryGetValue(tree, out var newTree))
        {
            newTree = await RemoveTargetAsync(repository, tree, directories);
            trees.Add(tree, newTree);
        }

        if (newTree == tree && !parentsChanged)
        {
            continue;
        }

        var original = await RunGitAsync(repository, ["cat-file", "commit", commit], encoding: Encoding.Latin1);
        var content = RewriteCommit(original, newTree, newParents);
        rewritten.Add(commit, (await RunGitAsync(repository, ["hash-object", "-t", "commit", "-w", "--stdin"], input: content)).Trim());
    }

    Console.WriteLine($"已检查全部 {commits.Length} 个提交，正在验证新历史。");

    var newTip = rewritten.GetValueOrDefault(tip, tip);
    var remaining = await RunGitAsync(repository, ["log", "--full-history", "-1", "--format=%H", newTip, "--", $":(top,literal){target}/"]);
    if (newTip == tip || !string.IsNullOrWhiteSpace(remaining))
    {
        throw new InvalidOperationException("清理结果未通过验证，未更新当前分支。");
    }

    if ((await RunGitAsync(repository, ["symbolic-ref", "--quiet", "HEAD"])).Trim() != branch ||
        (await RunGitAsync(repository, ["rev-parse", "--verify", branch])).Trim() != tip)
    {
        throw new InvalidOperationException("当前分支在运行期间发生变化，未更新分支。");
    }

    // A two-tree update leaves unrelated staged and unstaged changes intact.
    await RunGitAsync(repository, ["read-tree", "-m", "-u", tip, newTip]);
    try
    {
        await RunGitAsync(repository, ["update-ref", "-m", "Remove .coding-agent from branch history", branch, newTip, tip]);
    }
    catch (InvalidOperationException)
    {
        await RunGitAsync(repository, ["read-tree", "-m", "-u", newTip, tip]);
        throw;
    }

    Console.WriteLine($"已验证并更新当前分支 {branch}（重写 {rewritten.Count} 个提交）。其他分支、标签和远端未改动。");
    return 0;
}
catch (Win32Exception ex)
{
    Console.Error.WriteLine($"无法启动 Git：{ex.Message}");
    return 1;
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (IOException ex)
{
    Console.Error.WriteLine($"文件操作失败：{ex.Message}");
    return 1;
}

static string[] Lines(string value) => value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

static async Task<string> RemoveTargetAsync(string repository, string tree, Dictionary<string, string?> directories)
{
    const string directory = "WPFDemo";
    const string entryName = ".coding-agent";
    var entries = (await RunGitAsync(repository, ["ls-tree", "-z", tree], encoding: Encoding.Latin1))
        .Split('\0', StringSplitOptions.RemoveEmptyEntries);
    var position = Array.FindIndex(entries, entry => entry.StartsWith("040000 tree ", StringComparison.Ordinal) && entry.EndsWith($"\t{directory}", StringComparison.Ordinal));
    if (position < 0)
    {
        return tree;
    }

    const int prefixLength = 12;
    var directoryEntry = entries[position];
    var oldDirectory = directoryEntry[prefixLength..directoryEntry.IndexOf('\t')];
    if (!directories.TryGetValue(oldDirectory, out var newDirectory))
    {
        var children = (await RunGitAsync(repository, ["ls-tree", "-z", oldDirectory], encoding: Encoding.Latin1))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var kept = children.Where(entry => !(entry.StartsWith("040000 tree ", StringComparison.Ordinal) && entry.EndsWith($"\t{entryName}", StringComparison.Ordinal))).ToArray();
        newDirectory = kept.Length == children.Length ? oldDirectory :
            kept.Length == 0 ? null : await WriteTreeAsync(repository, kept);
        directories.Add(oldDirectory, newDirectory);
    }

    if (newDirectory == oldDirectory)
    {
        return tree;
    }

    if (newDirectory is null)
    {
        return await WriteTreeAsync(repository, entries.Where((_, index) => index != position));
    }

    entries[position] = $"040000 tree {newDirectory}\t{directory}";
    return await WriteTreeAsync(repository, entries);
}

static async Task<string> WriteTreeAsync(string repository, IEnumerable<string> entries)
{
    var input = Encoding.Latin1.GetBytes(string.Concat(entries.Select(entry => entry + '\0')));
    return (await RunGitAsync(repository, ["mktree", "-z"], input: input)).Trim();
}

static byte[] RewriteCommit(string original, string tree, string[] parents)
{
    var separator = original.IndexOf("\n\n", StringComparison.Ordinal);
    if (separator < 0)
    {
        throw new InvalidOperationException("无法解析原始提交对象。");
    }

    var result = new StringBuilder().Append("tree ").Append(tree).Append('\n');
    foreach (var parent in parents)
    {
        result.Append("parent ").Append(parent).Append('\n');
    }

    // A rewritten commit cannot keep signatures or merge tags for the old object.
    var skip = false;
    foreach (var header in original[..separator].Split('\n'))
    {
        if (!header.StartsWith(' '))
        {
            skip = header.StartsWith("tree ", StringComparison.Ordinal) || header.StartsWith("parent ", StringComparison.Ordinal) ||
                header.StartsWith("gpgsig ", StringComparison.Ordinal) || header.StartsWith("gpgsig-sha256 ", StringComparison.Ordinal) ||
                header.StartsWith("mergetag ", StringComparison.Ordinal);
        }

        if (!skip)
        {
            result.Append(header).Append('\n');
        }
    }

    result.Append('\n').Append(original.AsSpan(separator + 2));
    return Encoding.Latin1.GetBytes(result.ToString());
}

static async Task<string> RunGitAsync(string repository, string[] arguments, byte[]? input = null, Encoding? encoding = null)
{
    var startInfo = new ProcessStartInfo("git")
    {
        WorkingDirectory = repository,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = input is not null,
        StandardOutputEncoding = encoding ?? Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };
    startInfo.ArgumentList.Add("--no-pager");
    startInfo.ArgumentList.Add("--no-replace-objects");
    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    using var process = Process.Start(startInfo) ?? throw new Win32Exception("Git 进程未启动。");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (input is not null)
    {
        await process.StandardInput.BaseStream.WriteAsync(input);
        process.StandardInput.Close();
    }

    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"Git {arguments[0]} 失败：{(await error).Trim()}");
    }

    return await output;
}
