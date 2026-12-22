namespace VirtualFileExplorer.Core;

/// <summary>提供绝对逻辑路径下的文件操作。</summary>
public abstract class VirtualFileManager
{
    public abstract VirtualFolderInfo RootFolder { get; }
    public abstract StringComparer NameComparer { get; }

    /// <summary>查询条目；仅在位置缺失时返回 null。</summary>
    public abstract Task<VirtualFileSystemEntry?> GetEntryAsync(VirtualPath path, CancellationToken token = default);

    /// <summary>枚举目录的直接子项。</summary>
    public abstract Task<IReadOnlyList<VirtualFileSystemEntry>> GetEntriesAsync(VirtualPath path, CancellationToken token = default);

    /// <summary>打开由调用方释放的只读流。</summary>
    public abstract Task<Stream> OpenReadAsync(VirtualPath path, CancellationToken token = default);

    /// <summary>在现有父目录下创建一个目录。</summary>
    public abstract Task<VirtualFolderInfo> CreateFolderAsync(VirtualPath path, CancellationToken token = default);

    /// <summary>复制条目；目标是完整的新位置。</summary>
    public abstract Task<VirtualFileSystemEntry> CopyAsync(VirtualPath source, VirtualPath target, CancellationToken token = default);

    /// <summary>移动或改名；目标是完整的新位置。</summary>
    public abstract Task<VirtualFileSystemEntry> MoveAsync(VirtualPath source, VirtualPath target, CancellationToken token = default);

    /// <summary>删除现有条目，必要时与预期快照比较。</summary>
    public abstract Task DeleteAsync(VirtualPath path, bool recursive, VirtualFileSystemEntry? expected = null, CancellationToken token = default);

    /// <summary>暂存内容，在可选的提交回调后复核目标并提交；不释放内容流。</summary>
    public abstract Task<VirtualFileInfo> WriteFileAsync(VirtualPath path, Stream content, VirtualFileSystemEntry? expected,
        bool overwrite, DateTimeOffset? created, DateTimeOffset? modified, Func<CancellationToken, Task>? beforeCommit,
        CancellationToken token = default);

    /// <summary>更新指定的 UTC 时间；null 表示不修改。</summary>
    public abstract Task SetTimesAsync(VirtualPath path, DateTimeOffset? created, DateTimeOffset? modified, CancellationToken token = default);

    /// <summary>验证源目录与目标目录存在且实际位置不重叠。</summary>
    public abstract Task ValidateSyncRootsAsync(VirtualPath source, VirtualPath target, CancellationToken token = default);
}
