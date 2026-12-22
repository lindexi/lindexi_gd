namespace VirtualFileExplorer.Core.PhysicalFileManagers;

/// <summary>将一棵逻辑目录树映射到一个目录或多个具名挂载。</summary>
public sealed partial class PhysicalFileManager : VirtualFileManager
{
    private readonly Mount? _singleMount;
    private readonly Dictionary<string, (string Name, Mount Mount)> _mounts;
    private readonly string? _rootFolderName;

    /// <summary>将现有物理目录映射为逻辑根。</summary>
    public PhysicalFileManager(string rootPath, string? rootFolderName = null)
    {
        _mounts = new(NameComparer);
        var mount = CreateMount(rootPath);
        _singleMount = mount;
        _rootFolderName = rootFolderName ?? new DirectoryInfo(mount.SelectedPath).Name;
        RootFolder = (VirtualFolderInfo)Snapshot(ResolveMount(VirtualPath.Root, mount));
    }

    /// <summary>将每个具名目录映射到受保护的逻辑根子项。</summary>
    public PhysicalFileManager(IReadOnlyDictionary<string, string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (roots.Count == 0)
            throw new ArgumentException(Messages.Get("MountsRequired"), nameof(roots));

        _mounts = new(NameComparer);
        foreach (var (name, path) in roots)
        {
            var logical = VirtualPath.Root.Append(name);
            if (!_mounts.TryAdd(name, (name, CreateMount(path))))
                throw new ArgumentException(Messages.Format("NameCollision", logical), nameof(roots));
        }
        RootFolder = new VirtualFolderInfo(VirtualPath.Root) { CanCopy = false, CanMove = false, CanRename = false, CanDelete = false };
    }

    public override VirtualFolderInfo RootFolder { get; }
    public override StringComparer NameComparer { get; } = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <inheritdoc />
    public override Task<VirtualFileSystemEntry?> GetEntryAsync(VirtualPath path, CancellationToken token = default) => Task.Run(() =>
    {
        if (path == VirtualPath.Root && _singleMount is null)
            return RootFolder;
        var entry = Locate(path, token);
        return entry?.Info is null ? null : Snapshot(entry);
    }, token);

    /// <inheritdoc />
    public override Task<IReadOnlyList<VirtualFileSystemEntry>> GetEntriesAsync(VirtualPath path, CancellationToken token = default) =>
        Task.Run<IReadOnlyList<VirtualFileSystemEntry>>(() =>
        {
            var entries = new List<VirtualFileSystemEntry>();
            if (path == VirtualPath.Root && _singleMount is null)
            {
                foreach (var (name, mount) in _mounts.Values)
                {
                    token.ThrowIfCancellationRequested();
                    entries.Add(Snapshot(ResolveMount(VirtualPath.Root.Append(name), mount)));
                }
            }
            else
            {
                var directory = RequireDirectory(path, token);
                foreach (var child in ReadChildren(directory, token))
                    entries.Add(Snapshot(child));
            }
            return entries.AsReadOnly();
        }, token);

    /// <inheritdoc />
    public override Task<Stream> OpenReadAsync(VirtualPath path, CancellationToken token = default) =>
        Task.Run<Stream>(() => OpenRead(RequireEntry(path, token)), token);

    /// <inheritdoc />
    public override Task<VirtualFolderInfo> CreateFolderAsync(VirtualPath path, CancellationToken token = default) => Task.Run(() =>
    {
        var target = FindTarget(path, token);
        RequireAbsent(target);
        token.ThrowIfCancellationRequested();
        PhysicalOperations.CreateDirectory(target.PhysicalPath);
        return (VirtualFolderInfo)Snapshot(target with { Info = new DirectoryInfo(target.PhysicalPath) });
    }, token);

    /// <inheritdoc />
    public override Task<VirtualFileSystemEntry> CopyAsync(VirtualPath source, VirtualPath target, CancellationToken token = default) =>
        Task.Run(async () =>
        {
            var from = RequireMutableEntry(source, token);
            var to = FindTarget(target, token);
            RequireAbsent(to);
            if (Contains(from.PhysicalPath, to.PhysicalPath))
                throw new IOException(Messages.Format("Overlap", source, target));
            if (Snapshot(from) is VirtualFileInfo file)
            {
                await using var input = OpenRead(from);
                return (VirtualFileSystemEntry)await WriteFileAsync(target, input, null, false, file.CreatedTime, file.LastWriteTime,
                    ct => Task.Run(() => VerifyExpected(RequireMutableEntry(source, ct), file), ct), token).ConfigureAwait(false);
            }

            var stage = FindStage(to, token);
            PhysicalOperations.CreateDirectory(stage.PhysicalPath);
            var committed = false;
            try
            {
                await CopyDirectoryAsync(from, stage.Path, token).ConfigureAwait(false);
                to = VerifyStageParent(target, stage, token);
                RequireAbsent(to);
                var current = RequireMutableEntry(source, token);
                if (Contains(current.PhysicalPath, to.PhysicalPath))
                    throw new IOException(Messages.Format("Overlap", source, target));
                token.ThrowIfCancellationRequested();
                var stagedDirectory = RequireDirectory(stage.Path, token);
                if (!NameComparer.Equals(stagedDirectory.PhysicalPath, stage.PhysicalPath))
                    throw new IOException(Messages.Format("Changed", stage.Path));
                token.ThrowIfCancellationRequested();
                PhysicalOperations.Move(stage.PhysicalPath, to.PhysicalPath);
                committed = true;
            }
            finally
            {
                if (!committed)
                    CleanupStage(stage, directory: true);
            }
            return Snapshot(to with { Info = new DirectoryInfo(to.PhysicalPath) });
        }, token);

    /// <inheritdoc />
    public override Task<VirtualFileSystemEntry> MoveAsync(VirtualPath source, VirtualPath target, CancellationToken token = default) => Task.Run(() =>
    {
        var from = RequireMutableEntry(source, token);
        var to = FindTarget(target, token);
        var requestedName = target[target.Depth - 1];
        var caseOnly = to.Info is not null &&
            string.Equals(from.PhysicalPath, to.PhysicalPath, StringComparison.Ordinal) &&
            PathMatches(from.Path.Parent.GetValueOrDefault(), to.Path.Parent.GetValueOrDefault()) &&
            !string.Equals(from.Path.Name, requestedName, StringComparison.Ordinal);
        if (caseOnly)
        {
            var renamedPath = to.Path.Parent.GetValueOrDefault().Append(requestedName);
            to = new Location(renamedPath, Path.Combine(Path.GetDirectoryName(to.PhysicalPath)!, requestedName), null);
        }
        else
        {
            RequireAbsent(to);
            if (Contains(from.PhysicalPath, to.PhysicalPath))
                throw new IOException(Messages.Format("Overlap", source, target));
        }

        if (from.Info is DirectoryInfo)
            CheckTree(from, token);
        from = RequireMutableEntry(source, token);
        var checkedTarget = FindTarget(target, token);
        if (caseOnly)
        {
            if (!string.Equals(checkedTarget.PhysicalPath, from.PhysicalPath, StringComparison.Ordinal) ||
                !Contains(from.PhysicalPath, to.PhysicalPath))
                throw new IOException(Messages.Format("Changed", target));
        }
        else
        {
            RequireAbsent(checkedTarget);
            to = checkedTarget;
            if (Contains(from.PhysicalPath, to.PhysicalPath))
                throw new IOException(Messages.Format("Overlap", source, target));
        }
        token.ThrowIfCancellationRequested();
        PhysicalOperations.Move(from.PhysicalPath, to.PhysicalPath, caseOnly: caseOnly);
        return Snapshot(to with { Info = from.Info is DirectoryInfo ? new DirectoryInfo(to.PhysicalPath) : new FileInfo(to.PhysicalPath) });
    }, token);

    /// <inheritdoc />
    public override Task DeleteAsync(VirtualPath path, bool recursive, VirtualFileSystemEntry? expected = null, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var entry = RequireMutableEntry(path, token);
            if (expected is not null)
                VerifyExpected(entry, expected);
            if (entry.Info is DirectoryInfo && recursive)
            {
                CheckTree(entry, token);
                entry = RequireMutableEntry(path, token);
                if (expected is not null)
                    VerifyExpected(entry, expected);
            }
            token.ThrowIfCancellationRequested();
            if (entry.Info is DirectoryInfo)
                Directory.Delete(entry.PhysicalPath, recursive);
            else
                File.Delete(entry.PhysicalPath);
        }, token);

    /// <inheritdoc />
    public override Task SetTimesAsync(VirtualPath path, DateTimeOffset? created, DateTimeOffset? modified, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var entry = RequireMutableEntry(path, token);
            token.ThrowIfCancellationRequested();
            SetTimes(entry.Info!, created, modified);
        }, token);

    /// <inheritdoc />
    public override Task ValidateSyncRootsAsync(VirtualPath source, VirtualPath target, CancellationToken token = default) => Task.Run(() =>
    {
        var from = RequireDirectory(source, token);
        var to = RequireDirectory(target, token);
        if (Contains(from.PhysicalPath, to.PhysicalPath) || Contains(to.PhysicalPath, from.PhysicalPath))
            throw new IOException(Messages.Format("Overlap", source, target));
    }, token);

    private static FileStream OpenRead(Location entry)
    {
        RejectLink(entry);
        if (entry.Info is not FileInfo)
            throw new IOException(Messages.Format("FileRequired", entry.Path));
        return new FileStream(entry.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private static void RequireAbsent(Location target)
    {
        if (target.Info is not null)
            throw new IOException(Messages.Format("TargetExists", target.Path));
    }

    private static void SetTimes(FileSystemInfo info, DateTimeOffset? created, DateTimeOffset? modified)
    {
        if (created is { } creation)
            info.CreationTimeUtc = creation.UtcDateTime;
        if (modified is { } modification)
            info.LastWriteTimeUtc = modification.UtcDateTime;
    }

    private IEnumerable<Location> ReadChildren(Location directory, CancellationToken token)
    {
        var seen = new HashSet<string>(NameComparer);
        foreach (var info in ((DirectoryInfo)directory.Info!).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            var path = directory.Path.Append(info.Name);
            if (!seen.Add(info.Name))
                throw new IOException(Messages.Format("NameCollision", path));
            yield return new Location(path, info.FullName, info);
        }
    }

    private void CheckTree(Location directory, CancellationToken token)
    {
        foreach (var child in ReadChildren(directory, token))
        {
            RejectLink(child);
            if (child.Info is DirectoryInfo)
                CheckTree(child, token);
        }
    }
}
