using System.ComponentModel;
using System.Diagnostics;
using System.Text;

const string expectedFirstPrefix = "90d1e7e82";
const string boundary = "bc838ccd1c58387ad3e1459f6c2820a5ee592fb0";
const string expectedHead = "45188407fdae61d6f99c56994165df7bdc2148ba";
const string cleanRef = "refs/heads/clean/large-file-history";
const string backupRef = "refs/backup/large-file-history-45188407";
string[] paths =
[
    "Bp/MathGraph/Code/MathTest/FixedEActions/FixedEActions.exe",
    "Bp/MathGraph/Code/MathTest/FixedEActions/FixedEActions.pdb",
    "Bp/MathGraph/Code/MathTest/RidgeActionDuel/RidgeActionDuel.exe",
    "Bp/MathGraph/Code/MathTest/RidgeActionDuel/RidgeActionDuel.pdb"
];

if (args.Length > 1 || (args.Length == 1 && args[0] != "--apply"))
{
    Console.Error.WriteLine("用法：dotnet run --file RewriteLargeFileHistory.cs -- [--apply]");
    return 2;
}

try
{
    var root = await GitTextAsync(Environment.CurrentDirectory, "rev-parse", "--show-toplevel");
    var head = await GitTextAsync(root, "rev-parse", "--verify", "HEAD");
    if (head != expectedHead)
    {
        throw new InvalidOperationException($"当前 HEAD 为 {head}，与诊断时的 {expectedHead} 不一致。请重新诊断。");
    }

    var range = await GitTextAsync(root, "rev-list", "--reverse", $"{boundary}..{head}");
    var commits = range.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (commits.Length != 6 || !commits[0].StartsWith(expectedFirstPrefix, StringComparison.Ordinal) || commits[^1] != head)
    {
        throw new InvalidOperationException($"提交范围与诊断结果不一致：预期 6 个提交，从 {expectedFirstPrefix} 开始并在 {head} 结束；实际为 {commits.Length} 个，首个为 {commits.FirstOrDefault() ?? "（无）"}。");
    }

    var first = commits[0];

    if ((await GitTextAsync(root, ["ls-tree", "-r", boundary, "--", .. paths])).Length != 0)
    {
        throw new InvalidOperationException("保留的基线已包含目标路径，不能从指定起点清理。");
    }

    var originals = new List<(string Hash, string[] Headers, byte[] Message)>();
    var expectedParent = boundary;
    foreach (var hash in commits)
    {
        var raw = await GitAsync(root, ["cat-file", "commit", hash]);
        var separator = raw.AsSpan().IndexOf("\n\n"u8);
        if (separator < 0)
        {
            throw new InvalidOperationException($"无法解析提交 {hash}。");
        }

        // Latin-1 保证提交头中的原始字节可无损往返，不依赖提交的文字编码。
        var headers = Encoding.Latin1.GetString(raw, 0, separator).Split('\n');
        var parents = headers.Where(line => line.StartsWith("parent ", StringComparison.Ordinal)).ToArray();
        if (headers.Length == 0 || !headers[0].StartsWith("tree ", StringComparison.Ordinal) ||
            parents.Length != 1 || parents[0] != $"parent {expectedParent}")
        {
            throw new InvalidOperationException($"提交 {hash} 不在预期的单父提交链上。");
        }

        if (headers.Any(line => line.StartsWith("gpgsig", StringComparison.Ordinal) || line.StartsWith("mergetag ", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"提交 {hash} 包含签名或合并标签，不能无损保留该元数据。");
        }

        originals.Add((hash, headers, raw[(separator + 2)..]));
        expectedParent = hash;
    }

    if ((await GitTextAsync(root, "for-each-ref", $"--contains={first}", "--format=%(refname)", "refs/remotes")).Length > 0)
    {
        throw new InvalidOperationException("本地远端跟踪引用已包含起点。请先确认发布状态。");
    }

    var foundPaths = new HashSet<string>(StringComparer.Ordinal);
    foreach (var hash in commits)
    {
        var targets = (await GitTextAsync(root, ["ls-tree", "-r", "--name-only", hash, "--", .. paths]))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hash == first && paths.Where(path => path.EndsWith(".exe", StringComparison.Ordinal))
                .Except(targets, StringComparer.Ordinal).Any())
        {
            throw new InvalidOperationException("起点提交中未找到预期的两个 EXE 路径。");
        }

        foundPaths.UnionWith(targets);
    }

    Console.WriteLine($"仓库：{root}\n保留基线：{boundary}\n清理提交（从旧到新）：\n{string.Join('\n', commits)}");
    Console.WriteLine($"从上述提交中移除：\n{string.Join('\n', paths.Where(foundPaths.Contains))}");
    var missingPaths = paths.Where(path => !foundPaths.Contains(path)).ToArray();
    if (missingPaths.Length > 0)
    {
        Console.WriteLine($"上述提交中未跟踪：\n{string.Join('\n', missingPaths)}");
    }

    Console.WriteLine($"清理分支：{cleanRef}\n备份引用：{backupRef}");
    if (args.Length == 0)
    {
        Console.WriteLine("仅预览，未写入仓库。确认后使用 --apply。");
        return 0;
    }

    var temporaryDirectory = Directory.CreateTempSubdirectory("git-clean-history-");
    try
    {
        // 使用独立索引，不改动当前工作树或真实索引。
        var index = Path.Combine(temporaryDirectory.FullName, "index");
        var newParent = boundary;
        foreach (var (hash, headers, message) in originals)
        {
            await GitAsync(root, ["read-tree", headers[0][5..]], index: index);
            await GitAsync(root, ["update-index", "--force-remove", "--", .. paths], index: index);
            var tree = Text(await GitAsync(root, ["write-tree"], index: index));
            if ((await GitTextAsync(root, ["ls-tree", "-r", tree, "--", .. paths])).Length != 0)
            {
                throw new InvalidOperationException($"清理后的树仍包含目标路径：{hash}。");
            }

            var changedPaths = await GitAsync(root, ["diff-tree", "-r", "--no-renames", "--no-ext-diff", "--ignore-submodules=none", "--name-status", "-z", headers[0][5..], tree]);
            var changes = Encoding.UTF8.GetString(changedPaths).Split('\0');
            for (var i = 0; i < changes.Length - 1; i += 2)
            {
                if (changes[i] != "D" || !paths.Contains(changes[i + 1], StringComparer.Ordinal))
                {
                    throw new InvalidOperationException($"清理会修改目标路径之外的内容：{hash}。");
                }
            }

            headers[0] = $"tree {tree}";
            headers[Array.FindIndex(headers, line => line.StartsWith("parent ", StringComparison.Ordinal))] = $"parent {newParent}";
            var headerBytes = Encoding.Latin1.GetBytes(string.Join('\n', headers) + "\n\n");
            var payload = new byte[headerBytes.Length + message.Length];
            headerBytes.CopyTo(payload, 0);
            message.CopyTo(payload, headerBytes.Length);
            newParent = Text(await GitAsync(root, ["hash-object", "-t", "commit", "-w", "--stdin"], input: payload));
            Console.WriteLine($"{hash} -> {newParent}");
        }

        // 在同一事务内创建两个引用；任一引用已存在时均不覆盖。
        var updates = Encoding.UTF8.GetBytes($"create {backupRef} {head}\ncreate {cleanRef} {newParent}\n");
        await GitAsync(root, ["update-ref", "--stdin"], input: updates);
        Console.WriteLine("已创建清理分支和备份引用。当前 HEAD 和工作树未切换，也没有推送。");
    }
    finally
    {
        temporaryDirectory.Delete(recursive: true);
    }

    return 0;
}
catch (Win32Exception exception)
{
    Console.Error.WriteLine($"无法启动 Git，请检查安装和 PATH：{exception.Message}");
    return 1;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (IOException exception)
{
    Console.Error.WriteLine($"文件操作失败：{exception.Message}");
    return 1;
}

static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimEnd('\r', '\n');

static async Task<string> GitTextAsync(string directory, params string[] arguments) =>
    Text(await GitAsync(directory, arguments));

static async Task<byte[]> GitAsync(string directory, string[] arguments, string? index = null, byte[]? input = null)
{
    var startInfo = new ProcessStartInfo("git")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardInput = true,
        StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardErrorEncoding = Encoding.UTF8
    };
    foreach (var option in new[] { "--no-pager", "--no-optional-locks", "--no-lazy-fetch", "--no-replace-objects", "--literal-pathspecs" })
    {
        startInfo.ArgumentList.Add(option);
    }

    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    if (index is not null)
    {
        startInfo.Environment["GIT_INDEX_FILE"] = index;
    }

    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 Git。");
    using var output = new MemoryStream();
    var readOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
    var readError = process.StandardError.ReadToEndAsync();
    var writeInput = WriteInputAsync(process.StandardInput.BaseStream, input);
    await Task.WhenAll(readOutput, readError, process.WaitForExitAsync());
    if (process.ExitCode != 0)
    {
        var failure = $"git {string.Join(' ', arguments)} 失败（退出码 {process.ExitCode}）：{(await readError).Trim()}";
        try
        {
            await writeInput;
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException(failure, exception);
        }

        throw new InvalidOperationException(failure);
    }

    await writeInput;
    return output.ToArray();
}

static async Task WriteInputAsync(Stream stream, byte[]? input)
{
    await using (stream)
    {
        if (input is not null)
        {
            await stream.WriteAsync(input);
        }
    }
}
