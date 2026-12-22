namespace VirtualFileExplorer.Core;

/// <summary>表示从浏览起点到当前目录的一个面包屑项。</summary>
public class RelativeFolderLink
{
    /// <summary>创建指向逻辑目录的面包屑项。</summary>
    public RelativeFolderLink(string name, VirtualPath path, bool isCurrent)
    {
        Name = name;
        Path = path;
        IsCurrent = isCurrent;
    }

    public string Name { get; }

    public VirtualPath Path { get; }

    public bool IsCurrent { get; }

    public override string ToString()
    {
        return Name;
    }
}
