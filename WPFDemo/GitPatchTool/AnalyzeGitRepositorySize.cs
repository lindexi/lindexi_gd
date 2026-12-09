using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

const int limit = 30;
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
var progress = Stopwatch.StartNew();
var progressInterval = TimeSpan.FromSeconds(3);

try
{
    var root = (await GitAsync(Directory.GetCurrentDirectory(), ["rev-parse", "--show-toplevel"])).TrimEnd('\r', '\n');
    Console.WriteLine($"仓库：{root}");
    Console.Error.WriteLine("正在枚举本地所有引用可达的 Git 对象…");
    var objects = new StringBuilder();
    var objectCount = 0;
    await ScanGitAsync(root, ["rev-list", "--objects", "--all", "--no-object-names"], '\n', line =>
    {
        objects.Append(line).Append('\n');
        objectCount++;
        if (ShouldReportProgress())
        {
            Console.Error.WriteLine($"已枚举 {objectCount:N0} 个 Git 对象。");
        }
    });

    Console.Error.WriteLine($"正在读取 {objectCount:N0} 个 Git 对象的大小…");
    var blobs = new Dictionary<string, long>(StringComparer.Ordinal);
    var measuredCount = 0;
    await ScanGitAsync(root, ["cat-file", "--batch-check=%(objectname) %(objecttype) %(objectsize)"], '\n', line =>
    {
        var fields = line.Split(' ');
        if (fields is [var id, "blob", var size])
        {
            blobs.Add(id, long.Parse(size, CultureInfo.InvariantCulture));
        }
        else if (fields is [_, "missing"])
        {
            throw new InvalidOperationException($"本地缺少 Git 对象：{fields[0]}，无法完整统计。");
        }
        measuredCount++;
        if (ShouldReportProgress())
        {
            Console.Error.WriteLine($"已统计 {measuredCount:N0}/{objectCount:N0} 个对象，其中 {blobs.Count:N0} 个文件对象。");
        }
    }, objects.ToString());

    Console.Error.WriteLine("正在把文件对象归到首次扫描到的引入提交…");
    var commits = new List<(string Label, long Bytes, int Count, long Largest, string Path)>();
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var label = "";
    long bytes = 0;
    long largest = -1;
    var count = 0;
    var largestPath = "";
    var scannedCommits = 0;
    string? pendingObject = null;
    await ScanGitAsync(root, ["log", "--all", "--topo-order", "--reverse", "--root", "--diff-merges=first-parent",
        "--raw", "-z", "--no-abbrev", "--no-renames", "--no-notes", "--no-show-signature", "--format=%x01%H%x09%s"], '\0', value =>
    {
        var record = value.TrimStart('\r', '\n');
        if (pendingObject is { } id)
        {
            pendingObject = null;
            if (blobs.TryGetValue(id, out var size) && seen.Add(id))
            {
                bytes += size;
                count++;
                if (size > largest)
                {
                    largest = size;
                    largestPath = value;
                }
            }
        }
        else if (record.StartsWith('\u0001'))
        {
            SaveCommit();
            label = record[1..];
            bytes = 0;
            count = 0;
            largest = -1;
            largestPath = "";
            scannedCommits++;
        }
        else if (record.StartsWith(':'))
        {
            pendingObject = record.Split(' ', StringSplitOptions.RemoveEmptyEntries)[3];
        }

        if (ShouldReportProgress())
        {
            Console.Error.WriteLine($"已扫描 {scannedCommits:N0} 个提交，已归属 {seen.Count:N0}/{blobs.Count:N0} 个文件对象。");
        }
    });

    SaveCommit();
    Console.WriteLine($"\n历史：新增去重文件内容最多的提交（前 {limit} 项）");
    Console.WriteLine($"已归属 {seen.Count:N0}/{blobs.Count:N0} 个文件对象，历史文件对象共 {FormatSize(blobs.Values.Sum())}（未压缩）。");
    foreach (var commit in commits.OrderByDescending(commit => commit.Bytes).Take(limit))
    {
        Console.WriteLine($"{FormatSize(commit.Bytes),14}  {commit.Label}  [{commit.Count} 个新对象；最大 {FormatSize(commit.Largest)}：{commit.Path}]");
    }

    Console.Error.WriteLine("正在扫描当前 HEAD 的文件…");
    var files = new List<(string Path, long Bytes, string? Reason)>();
    await ScanGitAsync(root, ["ls-tree", "-r", "-l", "-z", "--full-tree", "HEAD"], '\0', entry =>
    {
        var separator = entry.IndexOf('\t');
        var fields = entry[..separator].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is [_, "blob", _, var size])
        {
            var path = entry[(separator + 1)..];
            files.Add((path, long.Parse(size, CultureInfo.InvariantCulture), SuspectReason(path)));
        }

        if (ShouldReportProgress())
        {
            Console.Error.WriteLine($"已扫描当前 HEAD 的 {files.Count:N0} 个文件。");
        }
    });

    var sortedFiles = files.OrderByDescending(file => file.Bytes).ThenBy(file => file.Path, StringComparer.Ordinal).ToArray();
    Console.WriteLine($"\n当前 HEAD：最大的已跟踪文件（前 {limit} 项）");
    Console.WriteLine($"共 {files.Count:N0} 个已提交文件，按路径合计 {FormatSize(files.Sum(file => file.Bytes))}。");
    foreach (var file in sortedFiles.Take(limit))
    {
        Console.WriteLine($"{FormatSize(file.Bytes),14}  {file.Path}");
    }

    var suspects = sortedFiles.Where(file => file.Reason is not null).ToArray();
    Console.WriteLine($"\n当前 HEAD：疑似误签入的文件（前 {limit} 项，共 {suspects.Length:N0} 项，合计 {FormatSize(suspects.Sum(file => file.Bytes))}）");
    Console.WriteLine("按路径和扩展名推断，仅供人工核对；不包含未提交文件。");
    foreach (var file in suspects.Take(limit))
    {
        Console.WriteLine($"{FormatSize(file.Bytes),14}  {file.Path}  [{file.Reason}]");
    }

    Console.WriteLine("\n以上是未压缩的逻辑大小，不等同于 GitHub 的仓库体积；仅统计本地已有的引用和对象。");
    return 0;

    void SaveCommit()
    {
        if (count != 0)
        {
            commits.Add((label, bytes, count, largest, largestPath));
        }
    }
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
    Console.Error.WriteLine($"读取 Git 数据失败：{ex.Message}");
    return 1;
}

static string FormatSize(long bytes) => bytes switch
{
    >= 1L << 30 => $"{bytes / (double)(1L << 30):N2} GiB",
    >= 1L << 20 => $"{bytes / (double)(1L << 20):N2} MiB",
    >= 1L << 10 => $"{bytes / (double)(1L << 10):N2} KiB",
    _ => $"{bytes:N0} B"
};

static string? SuspectReason(string path)
{
    var parts = path.ToLowerInvariant().Split('/');
    if (parts[..^1].Any(part => part is ".coding-agent" or ".vs" or ".idea" or "__pycache__" or ".pytest_cache"))
    {
        return "工具状态或缓存";
    }

    if (parts[..^1].Any(part => part is "bin" or "obj" or "testresults" or "artifacts" or "coverage"))
    {
        return "可能是构建或测试输出";
    }

    if (parts[..^1].Contains("node_modules"))
    {
        return "可能是本地依赖目录";
    }

    return Path.GetExtension(parts[^1]) switch
    {
        ".user" or ".suo" => "可能是本地 IDE 配置",
        ".pdb" or ".dmp" => "可能是调试产物",
        ".log" or ".tmp" or ".bak" => "可能是日志、临时文件或备份",
        _ => null
    };
}

bool ShouldReportProgress()
{
    if (progress.Elapsed < progressInterval)
    {
        return false;
    }

    progress.Restart();
    return true;
}

Task ScanGitAsync(string directory, string[] arguments, char separator, Action<string> onRecord, string? input = null) =>
    GitAsync(directory, arguments, input, reader => ReadRecordsAsync(reader, separator, onRecord));

static async Task<string> ReadRecordsAsync(StreamReader reader, char separator, Action<string> onRecord)
{
    if (separator == '\n')
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            onRecord(line);
        }

        return string.Empty;
    }

    var buffer = new char[8192];
    var pending = new StringBuilder();
    int length;
    while ((length = await reader.ReadAsync(buffer.AsMemory())) != 0)
    {
        var offset = 0;
        while (offset < length)
        {
            var end = Array.IndexOf(buffer, separator, offset, length - offset);
            if (end < 0)
            {
                pending.Append(buffer, offset, length - offset);
                break;
            }

            pending.Append(buffer, offset, end - offset);
            if (pending.Length != 0)
            {
                onRecord(pending.ToString());
                pending.Clear();
            }

            offset = end + 1;
        }
    }

    if (pending.Length != 0)
    {
        onRecord(pending.ToString());
    }

    return string.Empty;
}

static async Task SendInputAsync(StreamWriter writer, string input)
{
    using (writer)
    {
        await writer.WriteAsync(input);
    }
}

async Task<string> GitAsync(string directory, string[] arguments, string? input = null, Func<StreamReader, Task<string>>? readOutput = null)
{
    var start = new ProcessStartInfo("git")
    {
        WorkingDirectory = directory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = input is not null,
        StandardOutputEncoding = utf8,
        StandardErrorEncoding = utf8
    };
    if (input is not null)
    {
        start.StandardInputEncoding = utf8;
    }

    start.Environment["GIT_NO_LAZY_FETCH"] = "1";
    start.ArgumentList.Add("--no-pager");
    start.ArgumentList.Add("--no-replace-objects");
    foreach (var argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Git 进程未启动。");
    var error = process.StandardError.ReadToEndAsync();
    var output = readOutput?.Invoke(process.StandardOutput) ?? process.StandardOutput.ReadToEndAsync();
    var send = input is null ? Task.CompletedTask : SendInputAsync(process.StandardInput, input);
    try
    {
        await output;
    }
    catch
    {
        if (!process.HasExited)
        {
            process.Kill();
        }

        await process.WaitForExitAsync();
        await error;
        await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        throw;
    }

    await process.WaitForExitAsync();
    var diagnostics = await error;
    if (process.ExitCode != 0)
    {
        await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        throw new InvalidOperationException($"Git {arguments[0]} 失败：{diagnostics.Trim()}");
    }

    await send;
    return await output;
}
