using System.IO;
using VirtualFileExplorer.Core;

namespace VirtualFileExplorer.TestSupport;

internal sealed class MemoryFileManager : VirtualFileManager
{
    private readonly Dictionary<VirtualPath, Node> entries = [];

    internal MemoryFileManager()
    {
        entries.Add(VirtualPath.Root, new(RootFolder, null));
    }

    public override VirtualFolderInfo RootFolder { get; } = new(VirtualPath.Root)
    {
        CanCopy = false, CanMove = false, CanRename = false, CanDelete = false
    };

    public override StringComparer NameComparer => StringComparer.Ordinal;

    internal Action? Staged { get; set; }

    internal void SeedFileWithUnknownLength(VirtualPath path, byte[] content, DateTimeOffset? modified = null)
    {
        RequireTargetParent(path);
        if (entries.GetValueOrDefault(path)?.Snapshot is VirtualFolderInfo)
            throw new IOException($"A folder already exists at {path}.");
        entries[path] = new(new VirtualFileInfo(path, null) { LastWriteTime = modified }, (byte[])content.Clone());
    }

    public override Task<VirtualFileSystemEntry?> GetEntryAsync(VirtualPath path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireAbsolute(path);
        return Task.FromResult(entries.GetValueOrDefault(path)?.Snapshot);
    }

    public override Task<IReadOnlyList<VirtualFileSystemEntry>> GetEntriesAsync(VirtualPath path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireFolder(path);
        return Task.FromResult<IReadOnlyList<VirtualFileSystemEntry>>(Children(path).ToArray());
    }

    public override Task<Stream> OpenReadAsync(VirtualPath path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var node = RequireEntry(path);
        if (node.Content is not { } content)
            throw new IOException($"Not a file: {path}.");
        return Task.FromResult<Stream>(new MemoryStream(content, writable: false));
    }

    public override Task<VirtualFolderInfo> CreateFolderAsync(VirtualPath path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireAbsentTarget(path);
        var folder = new VirtualFolderInfo(path);
        entries.Add(path, new(folder, null));
        return Task.FromResult(folder);
    }

    public override Task<VirtualFileSystemEntry> CopyAsync(VirtualPath source, VirtualPath target, CancellationToken token = default) =>
        Task.FromResult(Transfer(source, target, move: false, token));

    public override Task<VirtualFileSystemEntry> MoveAsync(VirtualPath source, VirtualPath target, CancellationToken token = default) =>
        Task.FromResult(Transfer(source, target, move: true, token));

    public override Task DeleteAsync(VirtualPath path, bool recursive, VirtualFileSystemEntry? expected = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireMutablePath(path);
        var actual = RequireEntry(path).Snapshot;
        if (expected is not null)
            VerifyExpected(path, expected);
        if (!recursive && actual is VirtualFolderInfo && Children(path).Any())
            throw new IOException($"The folder is not empty: {path}.");

        var subtree = GetSubtree(path, token);
        token.ThrowIfCancellationRequested();
        foreach (var (entryPath, _, _) in subtree)
            entries.Remove(entryPath);
        return Task.CompletedTask;
    }

    public override async Task<VirtualFileInfo> WriteFileAsync(VirtualPath path, Stream content, VirtualFileSystemEntry? expected,
        bool overwrite, DateTimeOffset? created, DateTimeOffset? modified, Func<CancellationToken, Task>? beforeCommit,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (overwrite ? expected is not VirtualFileInfo : expected is not null)
            throw new ArgumentException("Overwriting requires an expected file snapshot.", nameof(expected));

        token.ThrowIfCancellationRequested();
        CheckWriteTarget(path, expected);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, token).ConfigureAwait(false);
        Staged?.Invoke();
        if (beforeCommit is not null)
            await beforeCommit(token).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        CheckWriteTarget(path, expected);
        var committed = new VirtualFileInfo(path, buffer.Length)
        {
            CreatedTime = created?.ToUniversalTime(), LastWriteTime = modified?.ToUniversalTime()
        };
        entries[path] = new(committed, buffer.ToArray());
        return committed;
    }

    public override Task SetTimesAsync(VirtualPath path, DateTimeOffset? created, DateTimeOffset? modified, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireMutablePath(path);
        var node = RequireEntry(path);
        entries[path] = node with
        {
            Snapshot = SnapshotAt(node.Snapshot, path, created?.ToUniversalTime(), modified?.ToUniversalTime())
        };
        return Task.CompletedTask;
    }

    public override Task ValidateSyncRootsAsync(VirtualPath source, VirtualPath target, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        RequireFolder(source);
        RequireFolder(target);
        if (source.TryGetRelativePath(target, out _) || target.TryGetRelativePath(source, out _))
            throw new IOException($"Sync roots overlap: {source} and {target}.");
        return Task.CompletedTask;
    }

    private VirtualFileSystemEntry Transfer(VirtualPath source, VirtualPath target, bool move, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireMutablePath(source);
        RequireEntry(source);
        RequireAbsentTarget(target);
        if (source.TryGetRelativePath(target, out _))
            throw new IOException($"Cannot transfer {source} into itself.");

        var subtree = GetSubtree(source, token);
        token.ThrowIfCancellationRequested();
        foreach (var (path, relative, node) in subtree)
        {
            var destination = target.Resolve(relative);
            // File data is immutable after publication; writes always replace the whole node.
            entries.Add(destination, node with { Snapshot = SnapshotAt(node.Snapshot, destination) });
            if (move)
                entries.Remove(path);
        }
        return entries[target].Snapshot;
    }

    private List<(VirtualPath Path, VirtualPath Relative, Node Node)> GetSubtree(VirtualPath root, CancellationToken token)
    {
        List<(VirtualPath, VirtualPath, Node)> result = [];
        foreach (var (path, node) in entries)
        {
            token.ThrowIfCancellationRequested();
            if (root.TryGetRelativePath(path, out var relative))
                result.Add((path, relative, node));
        }
        return result;
    }

    private IEnumerable<VirtualFileSystemEntry> Children(VirtualPath path) =>
        entries.Values.Select(node => node.Snapshot).Where(entry => entry.Path.Parent == path);

    private Node RequireEntry(VirtualPath path)
    {
        RequireAbsolute(path);
        return entries.GetValueOrDefault(path) ?? throw new FileNotFoundException($"Entry not found: {path}.");
    }

    private void RequireFolder(VirtualPath path)
    {
        RequireAbsolute(path);
        if (entries.GetValueOrDefault(path)?.Snapshot is not VirtualFolderInfo)
            throw new DirectoryNotFoundException($"Folder not found: {path}.");
    }

    private static void RequireAbsolute(VirtualPath path)
    {
        if (!path.IsAbsolute)
            throw new ArgumentException("An absolute path is required.", nameof(path));
    }

    private static void RequireMutablePath(VirtualPath path)
    {
        RequireAbsolute(path);
        if (path.IsRoot)
            throw new NotSupportedException("The root cannot be modified.");
    }

    private void RequireTargetParent(VirtualPath path)
    {
        RequireMutablePath(path);
        RequireFolder(path.Parent.GetValueOrDefault());
    }

    private void RequireAbsentTarget(VirtualPath path)
    {
        RequireTargetParent(path);
        if (entries.ContainsKey(path))
            throw new IOException($"An entry already exists at {path}.");
    }

    private void CheckWriteTarget(VirtualPath path, VirtualFileSystemEntry? expected)
    {
        if (expected is null)
            RequireAbsentTarget(path);
        else
        {
            RequireTargetParent(path);
            VerifyExpected(path, expected);
        }
    }

    private void VerifyExpected(VirtualPath path, VirtualFileSystemEntry expected)
    {
        var actual = entries.GetValueOrDefault(path)?.Snapshot;
        if (actual is null || actual.Path != expected.Path || actual.EntryType != expected.EntryType ||
            actual.IsLink != expected.IsLink || actual.CreatedTime != expected.CreatedTime || actual.LastWriteTime != expected.LastWriteTime ||
            (actual as VirtualFileInfo)?.Length != (expected as VirtualFileInfo)?.Length)
            throw new IOException($"Entry changed: {path}.");
    }

    private static VirtualFileSystemEntry SnapshotAt(VirtualFileSystemEntry entry, VirtualPath path,
        DateTimeOffset? created = null, DateTimeOffset? modified = null) => entry is VirtualFileInfo file
        ? new VirtualFileInfo(path, file.Length)
        {
            CreatedTime = created ?? entry.CreatedTime, LastWriteTime = modified ?? entry.LastWriteTime, LastAccessTime = entry.LastAccessTime
        }
        : new VirtualFolderInfo(path)
        {
            CreatedTime = created ?? entry.CreatedTime, LastWriteTime = modified ?? entry.LastWriteTime, LastAccessTime = entry.LastAccessTime
        };

    private sealed record Node(VirtualFileSystemEntry Snapshot, byte[]? Content);
}
