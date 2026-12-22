using System.IO.Enumeration;
using VirtualFileExplorer.Core;

namespace FolderSync.Core;

public sealed class SyncPlan
{
    private readonly VirtualFileManager manager;
    private readonly VirtualPath source, target;
    private readonly bool compareContent;
    private readonly string[] patterns;
    private IReadOnlySet<Change> hidden = new HashSet<Change>();

    private SyncPlan(VirtualFileManager manager, VirtualPath source, VirtualPath target, string rules, bool compareContent)
    {
        this.manager = manager;
        this.source = source;
        this.target = target;
        this.compareContent = compareContent;
        patterns = rules.Replace('\\', '/').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public SyncItem Selection { get; private set; } = new(VirtualPath.RelativeRoot, null, null, Change.Mixed, []);
    public IReadOnlyList<SyncItem> Items => Selection.Children;

    /// <summary>隐藏指定操作，保留匹配项的祖先路径。隐藏项不参与同步。</summary>
    public void Filter(IReadOnlySet<Change> hidden)
    {
        this.hidden = hidden;
        Selection.Filter(hidden);
    }

    /// <summary>扫描同一管理器中的两个绝对逻辑目录，生成从源到目标的可选操作树。</summary>
    public static async Task<SyncPlan> CompareAsync(VirtualFileManager manager, VirtualPath source, VirtualPath target,
        string rules, bool compareContent, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (!source.IsAbsolute) throw new ArgumentException(null, nameof(source));
        if (!target.IsAbsolute) throw new ArgumentException(null, nameof(target));
        var plan = new SyncPlan(manager, source, target, rules, compareContent);
        await manager.ValidateSyncRootsAsync(source, target, token).ConfigureAwait(false);
        var items = await plan.ScanAsync(VirtualPath.RelativeRoot, source, target, token).ConfigureAwait(false);
        plan.Selection = new(VirtualPath.RelativeRoot, null, null, Change.Mixed, items);
        return plan;
    }

    private bool Ignored(VirtualPath path)
    {
        var relative = path.ToString()[2..];
        var full = $"/{relative}/";
        var ignoreCase = manager.NameComparer.Equals("a", "A");
        foreach (var pattern in patterns)
        {
            var rule = pattern.Trim('/');
            if (FileSystemName.MatchesSimpleExpression(rule, path.Name, ignoreCase) ||
                FileSystemName.MatchesSimpleExpression(rule, relative, ignoreCase) ||
                FileSystemName.MatchesSimpleExpression(rule, full, ignoreCase)) return true;
        }
        return false;
    }

    private async Task<Dictionary<string, VirtualFileSystemEntry>> EntriesAsync(VirtualPath? path, CancellationToken token)
    {
        var entries = new Dictionary<string, VirtualFileSystemEntry>(manager.NameComparer);
        if (path is not { } directory) return entries;
        foreach (var entry in await manager.GetEntriesAsync(directory, token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (!entries.TryAdd(entry.Name, entry))
                throw SyncErrors.DuplicateName(entry.Path);
        }
        return entries;
    }

    private async Task<List<SyncItem>> ScanAsync(VirtualPath path, VirtualPath? leftPath, VirtualPath? rightPath, CancellationToken token)
    {
        var left = await EntriesAsync(leftPath, token).ConfigureAwait(false);
        var right = await EntriesAsync(rightPath, token).ConfigureAwait(false);
        List<SyncItem> result = [];
        foreach (var name in left.Keys.Union(right.Keys, manager.NameComparer).Order(manager.NameComparer))
        {
            token.ThrowIfCancellationRequested();
            var relative = path.Append(name);
            var a = left.GetValueOrDefault(name);
            var b = right.GetValueOrDefault(name);
            var folder = a is VirtualFolderInfo || b is VirtualFolderInfo;
            var action = (a, b) switch
            {
                _ when folder && Ignored(relative) => Change.Skipped,
                ({ IsLink: true }, _) or (_, { IsLink: true }) => Change.Skipped,
                (null, { CanDelete: false }) or ({ CanCopy: false }, null) => Change.Skipped,
                (null, _) => Change.Delete,
                (_, null) => Change.Create,
                _ when a.EntryType != b.EntryType => Change.Conflict,
                _ when folder => Change.Equal,
                (VirtualFileInfo x, VirtualFileInfo y) when !await SameFileAsync(x, y, token).ConfigureAwait(false) =>
                    x.CanCopy ? Change.Replace : Change.Skipped,
                _ => Change.Equal
            };
            var children = folder && action is not (Change.Skipped or Change.Conflict)
                ? await ScanAsync(relative, a?.Path, b?.Path, token).ConfigureAwait(false) : [];
            result.Add(new(relative, a, b, action, children));
        }
        return result;
    }

    private async Task<bool> SameFileAsync(VirtualFileInfo a, VirtualFileInfo b, CancellationToken token)
    {
        if (a.Length is not null && b.Length is not null && a.Length != b.Length ||
            a.LastWriteTime is not null && b.LastWriteTime is not null && a.LastWriteTime != b.LastWriteTime)
            return false;
        if (!compareContent)
            return a.Length is not null && a.Length == b.Length && a.LastWriteTime is not null && a.LastWriteTime == b.LastWriteTime;

        await using var first = await manager.OpenReadAsync(a.Path, token).ConfigureAwait(false);
        await using var second = await manager.OpenReadAsync(b.Path, token).ConfigureAwait(false);
        var x = new byte[8192];
        var y = new byte[8192];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = await first.ReadAtLeastAsync(x, x.Length, false, token).ConfigureAwait(false);
            if (count != await second.ReadAtLeastAsync(y, y.Length, false, token).ConfigureAwait(false) ||
                !x.AsSpan(0, count).SequenceEqual(y.AsSpan(0, count))) return false;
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
            if (item.Action is Change.Create or Change.Replace || CanDelete(item)) yield return item;
            foreach (var child in Selected(item.VisibleChildren)) yield return child;
        }
    }

    private static bool CanDelete(SyncItem item) => item.Action == Change.Delete && item.Selected == true &&
        item.VisibleChildren.Count == item.Children.Count && item.Children.All(CanDelete);

    /// <summary>重新核对预览，先写入，再从叶节点开始删除。执行期间应锁定勾选状态。</summary>
    public async Task ApplyAsync(CancellationToken token, Action<SyncProgress>? report = null)
    {
        var changes = new Dictionary<SyncItem, VirtualFileSystemEntry?>();
        try
        {
            await ApplyCoreAsync(token, report, changes);
        }
        finally
        {
            if (changes.Count > 0) Selection.Refresh(changes, hidden);
        }
    }

    private async Task ApplyCoreAsync(CancellationToken token, Action<SyncProgress>? report,
        Dictionary<SyncItem, VirtualFileSystemEntry?> changes)
    {
        await manager.ValidateSyncRootsAsync(source, target, token).ConfigureAwait(false);
        var actions = Selected(Selection.VisibleChildren).ToArray();
        var completed = 0;
        foreach (var item in actions)
        {
            token.ThrowIfCancellationRequested();
            report?.Invoke(new(SyncStage.Verify, item.Path, completed, actions.Length));
            await VerifyAsync(item, token).ConfigureAwait(false);
            if (item.Action == Change.Delete && item.Right is VirtualFolderInfo folder)
                await VerifyFolderContentsAsync(item, folder.Path, token).ConfigureAwait(false);
            completed++;
        }

        var touched = new HashSet<SyncItem>();
        completed = 0;
        foreach (var item in actions.Where(i => i.Action != Change.Delete))
        {
            token.ThrowIfCancellationRequested();
            var from = item.Left ?? throw new InvalidOperationException();
            var stage = from is VirtualFolderInfo ? SyncStage.CreateFolder : item.Action == Change.Replace ? SyncStage.Replace : SyncStage.Copy;
            var progress = new SyncProgress(stage, item.Path, completed, actions.Length, FileSize: (from as VirtualFileInfo)?.Length);
            report?.Invoke(progress);
            await VerifyAsync(item, token).ConfigureAwait(false);
            var destination = item.Right?.Path ?? target.Resolve(item.Path);
            changes[item] = from is VirtualFolderInfo
                ? await manager.CreateFolderAsync(destination, token).ConfigureAwait(false)
                : await CopyAsync(item, from, destination, progress, report, token).ConfigureAwait(false);
            touched.Add(item.Parent!);
            completed++;
        }
        foreach (var item in actions.Reverse())
        {
            token.ThrowIfCancellationRequested();
            if (item.Action != Change.Delete) continue;
            report?.Invoke(new(SyncStage.Delete, item.Path, completed, actions.Length));
            var expected = await VerifyAsync(item, token).ConfigureAwait(false);
            await manager.DeleteAsync(item.Right!.Path, recursive: false, expected, token).ConfigureAwait(false);
            changes[item] = null;
            touched.Add(item.Parent!);
            completed++;
        }
        if (completed > 0)
            await RestoreFolderTimesAsync(Selection.VisibleChildren, token, completed, report, changes).ConfigureAwait(false);
        foreach (var directory in touched)
        {
            if (directory.Path.IsRoot || changes.TryGetValue(directory, out var stamp) && stamp == null) continue;
            var destination = directory.Right?.Path ?? target.Resolve(directory.Path);
            changes[directory] = await GetFolderAsync(destination, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        report?.Invoke(new(SyncStage.Completed, VirtualPath.RelativeRoot, completed, actions.Length));
    }

    private async Task RestoreFolderTimesAsync(IReadOnlyList<SyncItem> items, CancellationToken token, int completed,
        Action<SyncProgress>? report, Dictionary<SyncItem, VirtualFileSystemEntry?> changes)
    {
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (item.Action == Change.Equal || item.Selected == false || item.Left is not VirtualFolderInfo folder) continue;
            await RestoreFolderTimesAsync(item.VisibleChildren, token, completed, report, changes).ConfigureAwait(false);
            if (item.Selected != true || item.Protected || item.VisibleChildren.Count != item.Children.Count ||
                folder.CreatedTime is null && folder.LastWriteTime is null) continue;
            report?.Invoke(new(SyncStage.RestoreTime, item.Path, completed, completed));
            var destination = item.Right?.Path ?? target.Resolve(item.Path);
            await GetFolderAsync(destination, token).ConfigureAwait(false);
            await manager.SetTimesAsync(destination, folder.CreatedTime, folder.LastWriteTime, token).ConfigureAwait(false);
            changes[item] = await GetFolderAsync(destination, token).ConfigureAwait(false);
        }
    }

    private async Task<VirtualFolderInfo> GetFolderAsync(VirtualPath path, CancellationToken token) =>
        await manager.GetEntryAsync(path, token).ConfigureAwait(false) is VirtualFolderInfo { IsLink: false } folder
            ? folder : throw SyncErrors.Changed(path);

    private async Task VerifyFolderContentsAsync(SyncItem item, VirtualPath path, CancellationToken token)
    {
        var actual = await EntriesAsync(path, token).ConfigureAwait(false);
        if (actual.Count != item.Children.Count || item.Children.Any(child => !actual.ContainsKey(child.Name)))
            throw SyncErrors.Changed(path);
    }

    private async Task<VirtualFileSystemEntry?> VerifyAsync(SyncItem item, CancellationToken token)
    {
        await CheckAsync(item.Left?.Path ?? source.Resolve(item.Path), item.Left, token).ConfigureAwait(false);
        return await CheckAsync(item.Right?.Path ?? target.Resolve(item.Path), item.Right, token).ConfigureAwait(false);
    }

    private async Task<VirtualFileSystemEntry?> CheckAsync(VirtualPath path, VirtualFileSystemEntry? expected, CancellationToken token)
    {
        var actual = await manager.GetEntryAsync(path, token).ConfigureAwait(false);
        if (actual is null && expected is null) return null;
        if (actual is not null && expected is not null && actual.EntryType == expected.EntryType &&
            actual.IsLink == expected.IsLink && actual.CreatedTime == expected.CreatedTime &&
            // A directory timestamp can lag behind child changes; selected deletions verify membership instead.
            (expected is VirtualFolderInfo || actual.LastWriteTime == expected.LastWriteTime) &&
            (actual as VirtualFileInfo)?.Length == (expected as VirtualFileInfo)?.Length)
            return actual;
        throw SyncErrors.Changed(path);
    }

    private async Task<VirtualFileInfo> CopyAsync(SyncItem item, VirtualFileSystemEntry from, VirtualPath destination,
        SyncProgress progress, Action<SyncProgress>? report, CancellationToken token)
    {
        await using var input = await manager.OpenReadAsync(from.Path, token).ConfigureAwait(false);
        if (report is null)
            return await WriteAsync(input).ConfigureAwait(false);

        using var tracked = new ProgressReadStream(input, bytes => report(progress with { BytesCopied = bytes }), token);
        return await WriteAsync(tracked).ConfigureAwait(false);

        Task<VirtualFileInfo> WriteAsync(Stream content) => manager.WriteFileAsync(destination, content, item.Right,
            item.Action == Change.Replace, from.CreatedTime, from.LastWriteTime, VerifyBeforeCommitAsync, token);

        async Task VerifyBeforeCommitAsync(CancellationToken commitToken)
        {
            await VerifyAsync(item, commitToken).ConfigureAwait(false);
        }
    }
}
