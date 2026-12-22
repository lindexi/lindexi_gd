namespace VirtualFileExplorer.Core.PhysicalFileManagers;

public sealed partial class PhysicalFileManager
{
    private readonly record struct Mount(string SelectedPath, string RealPath);

    private sealed record Location(VirtualPath Path, string PhysicalPath, FileSystemInfo? Info, bool IsMount = false)
    {
        internal bool IsLink => Info is not null && (Info.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    private static Mount CreateMount(string path) => new(NormalizeRoot(path), ResolveDirectory(NormalizeRoot(path)));

    private static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException(Messages.Get("PhysicalRootRequired"), nameof(path));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string ResolveDirectory(string path, int linksRemaining = 40)
    {
        var root = Path.GetPathRoot(path) ?? throw new IOException(Messages.Get("PhysicalRootRequired"));
        var current = root;
        foreach (var name in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, name);
            var flags = File.GetAttributes(next);
            if ((flags & FileAttributes.ReparsePoint) != 0)
            {
                // Walking the target's ancestors is necessary even if the link itself points to a non-link.
                if (linksRemaining == 0 || File.ResolveLinkTarget(next, returnFinalTarget: false) is not { } target)
                    throw new IOException(Messages.Format("LinkNotSupported", next));
                current = ResolveDirectory(NormalizeRoot(target.FullName), linksRemaining - 1);
            }
            else
            {
                if ((flags & FileAttributes.Directory) == 0)
                    throw new DirectoryNotFoundException(Messages.Format("DirectoryRequired", next));
                current = next;
            }
        }
        return current;
    }

    private Location ResolveMount(VirtualPath path, Mount mount)
    {
        var actual = ResolveDirectory(mount.SelectedPath);
        if (!NameComparer.Equals(actual, mount.RealPath) || !NameComparer.Equals(ResolveDirectory(mount.RealPath), mount.RealPath))
            throw new IOException(Messages.Format("RootChanged", path));
        return new Location(path, mount.RealPath, new DirectoryInfo(mount.RealPath), IsMount: true);
    }

    private static void RequireAbsolute(VirtualPath path)
    {
        if (!path.IsAbsolute)
            throw new ArgumentException(Messages.Get("AbsolutePathRequired"), nameof(path));
    }

    private Location? Locate(VirtualPath path, CancellationToken token)
    {
        RequireAbsolute(path);
        token.ThrowIfCancellationRequested();
        Location current;
        var index = 0;
        if (_singleMount is { } mount)
        {
            current = ResolveMount(VirtualPath.Root, mount);
        }
        else
        {
            if (path.IsRoot)
                throw new NotSupportedException(Messages.Get("SyntheticRoot"));
            if (!_mounts.TryGetValue(path[0], out var named))
                return null;
            current = ResolveMount(VirtualPath.Root.Append(named.Name), named.Mount);
            index = 1;
        }

        for (; index < path.Depth; index++)
        {
            token.ThrowIfCancellationRequested();
            if (current.IsLink)
                throw new IOException(Messages.Format("LinkNotSupported", current.Path));
            if (current.Info is not DirectoryInfo directory)
                return null;
            current = FindChild(current, directory, path[index], token);
            if (current.Info is null)
                return index == path.Depth - 1 ? current : null;
        }
        return current;
    }

    private Location FindChild(Location parent, DirectoryInfo directory, string name, CancellationToken token)
    {
        ValidatePhysicalName(name);
        FileSystemInfo? found = null;
        foreach (var info in directory.EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (!NameComparer.Equals(info.Name, name))
                continue;
            if (found is not null)
                throw new IOException(Messages.Format("NameCollision", parent.Path.Append(name)));
            found = info;
        }
        return found is null
            ? new Location(parent.Path.Append(name), Path.Combine(parent.PhysicalPath, name), null)
            : new Location(parent.Path.Append(found.Name), found.FullName, found);
    }

    private static void ValidatePhysicalName(string name)
    {
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || OperatingSystem.IsWindows() &&
            (name.EndsWith('.') || name.EndsWith(' ') || IsWindowsDevice(name)))
            throw new ArgumentException(Messages.Format("PhysicalName", name), nameof(name));
    }

    private static bool IsWindowsDevice(string name)
    {
        var dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            (stem[3] is >= '0' and <= '9' or '¹' or '²' or '³');
    }

    private Location RequireEntry(VirtualPath path, CancellationToken token)
    {
        var entry = Locate(path, token);
        return entry?.Info is not null ? entry : throw new FileNotFoundException(Messages.Format("MissingEntry", path));
    }

    private Location RequireDirectory(VirtualPath path, CancellationToken token)
    {
        var directory = Locate(path, token);
        if (directory?.Info is not DirectoryInfo || directory.IsLink)
            throw new DirectoryNotFoundException(Messages.Format("DirectoryRequired", path));
        return directory;
    }

    private void RequireMutablePath(VirtualPath path)
    {
        RequireAbsolute(path);
        if (path.IsRoot || _singleMount is null && path.Depth == 1)
            throw new NotSupportedException(Messages.Get("ProtectedRoot"));
    }

    private Location RequireMutableEntry(VirtualPath path, CancellationToken token)
    {
        RequireMutablePath(path);
        var entry = RequireEntry(path, token);
        RejectLink(entry);
        return entry;
    }

    private Location FindTarget(VirtualPath path, CancellationToken token)
    {
        RequireMutablePath(path);
        var parent = RequireDirectory(path.Parent.GetValueOrDefault(), token);
        return FindChild(parent, (DirectoryInfo)parent.Info!, path[path.Depth - 1], token);
    }

    private static void RejectLink(Location entry)
    {
        if (entry.IsLink)
            throw new IOException(Messages.Format("LinkNotSupported", entry.Path));
    }

    private bool Contains(string parent, string candidate)
    {
        if (NameComparer.Equals(parent, candidate))
            return true;
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return candidate.Length >= prefix.Length && NameComparer.Equals(prefix, candidate[..prefix.Length]);
    }

    private VirtualFileSystemEntry Snapshot(Location location)
    {
        // Do not read link targets for metadata; links can be broken or point outside a mount.
        if (location.IsLink)
            return location.Info is DirectoryInfo
                ? new VirtualFolderInfo(location.Path) { IsLink = true, CanCopy = false, CanMove = false, CanRename = false, CanDelete = false }
                : new VirtualFileInfo(location.Path, null) { IsLink = true, CanCopy = false, CanMove = false, CanRename = false, CanDelete = false };

        if (location.Info is DirectoryInfo directory)
        {
            return new VirtualFolderInfo(location.Path, location.Path.IsRoot ? _rootFolderName : null)
            {
                CreatedTime = directory.CreationTimeUtc,
                LastWriteTime = directory.LastWriteTimeUtc,
                LastAccessTime = directory.LastAccessTimeUtc,
                CanCopy = !location.IsMount,
                CanMove = !location.IsMount,
                CanRename = !location.IsMount,
                CanDelete = !location.IsMount
            };
        }

        var file = (FileInfo)location.Info!;
        return new VirtualFileInfo(location.Path, file.Length)
        {
            CreatedTime = file.CreationTimeUtc,
            LastWriteTime = file.LastWriteTimeUtc,
            LastAccessTime = file.LastAccessTimeUtc
        };
    }

    private void VerifyExpected(Location entry, VirtualFileSystemEntry expected)
    {
        if (entry.Info is null || Snapshot(entry) is var actual &&
            (!PathMatches(actual.Path, expected.Path) || actual.EntryType != expected.EntryType ||
             actual.IsLink != expected.IsLink || actual.CreatedTime != expected.CreatedTime ||
             actual.LastWriteTime != expected.LastWriteTime ||
             (actual as VirtualFileInfo)?.Length != (expected as VirtualFileInfo)?.Length))
            throw new IOException(Messages.Format("Changed", entry.Path));
    }

    private bool PathMatches(VirtualPath first, VirtualPath second)
    {
        if (first.IsAbsolute != second.IsAbsolute || first.Depth != second.Depth)
            return false;
        for (var i = 0; i < first.Depth; i++)
            if (!NameComparer.Equals(first[i], second[i]))
                return false;
        return true;
    }
}
