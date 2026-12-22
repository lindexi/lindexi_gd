namespace VirtualFileExplorer.Core;

/// <summary>标识条目是目录还是文件。</summary>
public enum VirtualFileSystemEntryType
{
    Folder,
    File
}

/// <summary>描述某一时刻的逻辑条目，不持有打开的文件或管理器。</summary>
public abstract class VirtualFileSystemEntry
{
    protected VirtualFileSystemEntry(VirtualPath path)
    {
        if (!path.IsAbsolute)
            throw new ArgumentException(Messages.Get("AbsolutePathRequired"), nameof(path));
        Path = path;
    }

    public VirtualPath Path { get; }
    public string Name => Path.Name ?? "/";
    public abstract VirtualFileSystemEntryType EntryType { get; }
    public DateTimeOffset? CreatedTime { get; init; }
    public DateTimeOffset? LastWriteTime { get; init; }
    public DateTimeOffset? LastAccessTime { get; init; }
    public bool IsLink { get; init; }
    public bool CanCopy { get; init; } = true;
    public bool CanMove { get; init; } = true;
    public bool CanRename { get; init; } = true;
    public bool CanDelete { get; init; } = true;
}

/// <summary>文件快照，长度未知时为 null。</summary>
public sealed class VirtualFileInfo : VirtualFileSystemEntry
{
    public VirtualFileInfo(VirtualPath path, long? length) : base(path)
    {
        if (path.IsRoot)
            throw new ArgumentException(Messages.Get("ProtectedRoot"), nameof(path));
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        Length = length;
    }

    public long? Length { get; }
    public override VirtualFileSystemEntryType EntryType => VirtualFileSystemEntryType.File;
}

/// <summary>目录快照，可提供不改变逻辑位置的显示别名。</summary>
public sealed class VirtualFolderInfo : VirtualFileSystemEntry
{
    public VirtualFolderInfo(VirtualPath path, string? displayName = null) : base(path)
    {
        DisplayName = displayName ?? Name;
    }

    public string DisplayName { get; }
    public override VirtualFileSystemEntryType EntryType => VirtualFileSystemEntryType.Folder;
}
