using System.IO.Enumeration;

namespace FolderSync.Core;

public sealed class SyncPlan
{
    private readonly string target, source;
    private readonly bool compareContent;
    private readonly string[] patterns;

    private SyncPlan(string left, string right, string rules, bool compareContent)
    {
        source = Root(left);
        target = Root(right);
        if (Contains(target, source) || Contains(source, target))
            throw new IOException($"目标与源目录不能相同或相互包含：{target}、{source}");
        this.compareContent = compareContent;
        patterns = rules.Replace('\\', '/').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public SyncItem Selection { get; private set; } = new("", null, null, Change.Mixed, []);
    public IReadOnlyList<SyncItem> Items => Selection.Children;

    /// <summary>隐藏指定操作，保留匹配项的祖先路径。隐藏项不参与同步。</summary>
    public void Filter(IReadOnlySet<Change> hidden)
    {
        this.hidden = hidden;
        Selection.Filter(hidden);
    }

    private IReadOnlySet<Change> hidden = new HashSet<Change>();

    /// <summary>扫描两侧目录，生成从左到右的可选操作树。</summary>
    public static Task<SyncPlan> CompareAsync(string left, string right, string rules, bool compareContent, CancellationToken token) =>
        Task.Run(() =>
        {
            var plan = new SyncPlan(left, right, rules, compareContent);
            plan.Selection = new("", null, null, Change.Mixed, plan.Scan("", true, true, token));
            return plan;
        }, token);

    private static string Root(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException($"请选择完整的目录路径：{path}");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            var attributes = File.GetAttributes(current);
            if (!attributes.HasFlag(FileAttributes.Directory)) throw new IOException($"请选择文件夹：{current}");
            if (attributes.HasFlag(FileAttributes.ReparsePoint) && Directory.ResolveLinkTarget(current, true) is { } resolved)
                current = Path.TrimEndingDirectorySeparator(resolved.FullName);
        }
        return current;
    }

    private static void CheckDirectory(DirectoryInfo directory, string root)
    {
        for (var current = directory; current != null; current = current.Parent)
        {
            var attributes = File.GetAttributes(current.FullName);
            if (!attributes.HasFlag(FileAttributes.Directory)) throw new IOException($"目录已被文件替换：{current.FullName}");
            if (attributes.HasFlag(FileAttributes.ReparsePoint) && current.LinkTarget != null)
                throw new IOException($"比较后目录已变为链接，请重新比较：{current.FullName}");
            if (current.FullName.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }

    private static bool Contains(string root, string path) =>
        Path.EndsInDirectorySeparator(root) ? path.StartsWith(root, StringComparison.OrdinalIgnoreCase) :
        path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase);

    private bool Ignored(string path)
    {
        path = path.Replace('\\', '/');
        var full = $"/{path}/";
        foreach (var pattern in patterns)
        {
            var rule = pattern.Trim('/');
            if (FileSystemName.MatchesSimpleExpression(rule, Path.GetFileName(path)) ||
                FileSystemName.MatchesSimpleExpression(rule, path) || FileSystemName.MatchesSimpleExpression(rule, full)) return true;
        }
        return false;
    }

    private static Dictionary<string, Stamp> Entries(string root, string path, bool exists, CancellationToken token)
    {
        var entries = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        if (!exists) return entries;
        foreach (var entry in new DirectoryInfo(Path.Combine(root, path)).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entry is DirectoryInfo) entry.Refresh();
            if (!entries.TryAdd(entry.Name, Stamp.Read(entry)))
                throw new IOException($"目录包含仅大小写不同的重名项：{entry.FullName}");
        }
        return entries;
    }

    private List<SyncItem> Scan(string path, bool hasLeft, bool hasRight, CancellationToken token)
    {
        var left = Entries(source, path, hasLeft, token);
        var right = Entries(target, path, hasRight, token);
        List<SyncItem> result = [];
        foreach (var name in left.Keys.Union(right.Keys, left.Comparer).Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var relative = Path.Combine(path, name);
            var a = left.GetValueOrDefault(name);
            var b = right.GetValueOrDefault(name);
            var folder = a?.Folder == true || b?.Folder == true;
            var action = (a, b) switch
            {
                _ when folder && Ignored(relative) => Change.Skipped,
                ({ Link: true }, _) or (_, { Link: true }) => Change.Skipped,
                (null, _) => Change.Delete,
                (_, null) => Change.Create,
                _ when a.Folder != b.Folder => Change.Conflict,
                _ when folder => Change.Equal,
                _ when a.Length != b.Length || a.Modified != b.Modified || compareContent && !SameContent(relative, token) => Change.Replace,
                _ => Change.Equal
            };
            var children = folder && action is not (Change.Skipped or Change.Conflict)
                ? Scan(relative, a != null, b != null, token) : [];
            result.Add(new(relative, a, b, action, children));
        }
        return result;
    }

    private bool SameContent(string path, CancellationToken token)
    {
        using var a = File.OpenRead(Path.Combine(target, path));
        using var b = File.OpenRead(Path.Combine(source, path));
        Span<byte> x = stackalloc byte[8192];
        Span<byte> y = stackalloc byte[8192];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = a.ReadAtLeast(x, x.Length, false);
            if (count != b.ReadAtLeast(y, y.Length, false) || !x[..count].SequenceEqual(y[..count])) return false;
            if (count == 0) return true;
        }
    }

    /// <summary>按树的当前勾选状态统计实际写入和删除的项目数。</summary>
    public (int Writes, int Deletes) CountSelected()
    {
        int writes = 0, deletes = 0;
        foreach (var item in Selected(Selection.VisibleChildren))
            if (item.Action == Change.Delete) deletes++; else writes++;
        return (writes, deletes);
    }

    private static IEnumerable<SyncItem> Selected(IReadOnlyList<SyncItem> items)
    {
        foreach (var item in items)
        {
            if (item.Selected == false) continue;
            if (item.Action is Change.Create or Change.Replace || item.Action == Change.Delete && item.Selected == true)
                yield return item;
            foreach (var child in Selected(item.VisibleChildren)) yield return child;
        }
    }

    /// <summary>重新核对预览，先写入，再从叶节点开始删除。执行期间应锁定勾选状态。</summary>
    public async Task ApplyAsync(CancellationToken token, Action<SyncProgress>? report = null)
    {
        var changes = new Dictionary<SyncItem, Stamp?>();
        try
        {
            await Task.Run(() => Apply(token, report, changes), token);
        }
        finally
        {
            if (changes.Count > 0) Selection.Refresh(changes, hidden);
        }
    }

    private void Apply(CancellationToken token, Action<SyncProgress>? report, Dictionary<SyncItem, Stamp?> changes)
    {
        CheckDirectory(new DirectoryInfo(source), source);
        CheckDirectory(new DirectoryInfo(target), target);
        var actions = Selected(Selection.VisibleChildren).ToArray();
        var completed = 0;
        foreach (var item in actions)
        {
            token.ThrowIfCancellationRequested();
            report?.Invoke(new(SyncStage.Verify, item.Path, completed, actions.Length));
            Verify(item);
            completed++;
        }
        completed = 0;
        foreach (var item in actions.Where(i => i.Action != Change.Delete))
        {
            token.ThrowIfCancellationRequested();
            var sourceInfo = item.Left!;
            var stage = sourceInfo.Folder ? SyncStage.CreateFolder : item.Action == Change.Replace ? SyncStage.Replace : SyncStage.Copy;
            var progress = new SyncProgress(stage, item.Path, completed, actions.Length, FileSize: sourceInfo.Length);
            report?.Invoke(progress);
            var destination = Path.Combine(target, item.Path);
            CheckDirectory(Directory.GetParent(destination)!, target);
            Verify(item);
            if (sourceInfo.Folder) Directory.CreateDirectory(destination);
            else Copy(item, destination, token, progress, report);
            changes[item] = sourceInfo;
            completed++;
        }
        foreach (var item in actions.Reverse())
        {
            token.ThrowIfCancellationRequested();
            if (item.Action == Change.Delete)
            {
                report?.Invoke(new(SyncStage.Delete, item.Path, completed, actions.Length));
                var destination = Path.Combine(target, item.Path);
                CheckDirectory(Directory.GetParent(destination)!, target);
                CheckDirectory(new DirectoryInfo(source), source);
                Verify(item, true);
                if (item.Right is { Folder: true }) Directory.Delete(destination, false);
                else File.Delete(destination);
                changes[item] = null;
                completed++;
            }
        }
        if (completed > 0) RestoreFolderTimes(Selection.VisibleChildren, token, completed, report, changes);
        foreach (var directory in actions.Select(i => i.Parent).Distinct())
        {
            if (directory is not { Path.Length: > 0 } || changes.TryGetValue(directory, out var stamp) && stamp == null) continue;
            changes[directory] = Stamp.Read(new DirectoryInfo(Path.Combine(target, directory.Path)));
        }
        report?.Invoke(new(SyncStage.Completed, string.Empty, completed, actions.Length));
    }

    private void RestoreFolderTimes(IReadOnlyList<SyncItem> items, CancellationToken token, int completed, Action<SyncProgress>? report, Dictionary<SyncItem, Stamp?> changes)
    {
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (item.Action == Change.Equal || item.Selected == false || item.Left is not { Folder: true } folder) continue;
            RestoreFolderTimes(item.VisibleChildren, token, completed, report, changes);
            if (item.Selected != true || item.Protected || item.VisibleChildren.Count != item.Children.Count) continue;
            report?.Invoke(new(SyncStage.RestoreTime, item.Path, completed, completed));
            var destination = Path.Combine(target, item.Path);
            CheckDirectory(new DirectoryInfo(destination), target);
            Directory.SetCreationTimeUtc(destination, folder.Created);
            Directory.SetLastWriteTimeUtc(destination, folder.Modified);
            changes[item] = folder;
        }
    }

    private void Verify(SyncItem item, bool childrenDeleted = false)
    {
        Check(Path.Combine(source, item.Path), item.Left, false);
        Check(Path.Combine(target, item.Path), item.Right, childrenDeleted);
    }

    private static void Check(string path, Stamp? expected, bool childrenDeleted)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            var actual = Stamp.Read(attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path));
            if (expected == actual || childrenDeleted && expected is { Folder: true } && actual == (expected with { Modified = actual.Modified })) return;
        }
        catch (FileNotFoundException) when (expected == null) { return; }
        catch (DirectoryNotFoundException) when (expected == null) { return; }
        throw new IOException($"比较后路径已发生变化，请重新比较：{path}");
    }

    private void Copy(SyncItem item, string destination, CancellationToken token, SyncProgress progress, Action<SyncProgress>? report)
    {
        var sourcePath = Path.Combine(source, item.Path);
        CheckDirectory(Directory.GetParent(sourcePath)!, source);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        using var input = File.OpenRead(sourcePath);
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                Span<byte> buffer = stackalloc byte[32768];
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(buffer[..read]);
                    report?.Invoke(progress with { BytesCopied = output.Position });
                }
            }
            File.SetCreationTimeUtc(temp, item.Left!.Created);
            File.SetLastWriteTimeUtc(temp, item.Left.Modified);
            token.ThrowIfCancellationRequested();
            Verify(item);
            File.Move(temp, destination, item.Action == Change.Replace);
        }
        finally { File.Delete(temp); }
    }
}
