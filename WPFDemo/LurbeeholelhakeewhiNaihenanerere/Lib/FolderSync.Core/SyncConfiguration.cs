using System.Xml;
using System.Xml.Linq;

namespace FolderSync.Core;

/// <summary>可独立保存的同步任务，不包含一次比较产生的文件清单。</summary>
public sealed record SyncConfiguration(string Name, string Source = "", string Target = "", bool CompareContent = false,
    string Rules = "", IReadOnlySet<Change>? Excluded = null)
{
    /// <summary>生成任务文件及工作区草稿共用的 XML 元素。</summary>
    public XElement ToXml() => new("FolderSync", new XAttribute("Version", 1),
        new XElement("Name", Name),
        new XElement("Folders", new XElement("Source", Source), new XElement("Target", Target)),
        new XElement("Comparison", new XElement("CompareContent", CompareContent)),
        new XElement("Ignore", Rules.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => new XElement("Folder", r))),
        new XElement("Filter", Excluded?.Order().Select(c => new XElement("Exclude", c))));

    /// <summary>解析任务配置，拒绝无法识别的筛选条件。</summary>
    public static SyncConfiguration FromXml(XElement root)
    {
        if (root.Name != "FolderSync" || (string?)root.Attribute("Version") != "1")
            throw new InvalidDataException($"无法识别任务格式：{root.Name}，版本：{root.Attribute("Version")?.Value}");
        XElement Require(XElement parent, string name)
        {
            var nodes = parent.Elements(name).Take(2).ToArray();
            return nodes.Length == 1 ? nodes[0] : throw new InvalidDataException($"{parent.Name} 中应有一个 {name} 节点。");
        }
        var name = Require(root, "Name").Value;
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("任务名称为空。");
        var folders = Require(root, "Folders");
        var content = Require(Require(root, "Comparison"), "CompareContent").Value;
        if (!bool.TryParse(content, out var compare)) throw new InvalidDataException($"无效的内容比较设置：{content}");
        var rules = Require(root, "Ignore");
        if (rules.Elements().Any(e => e.Name != "Folder")) throw new InvalidDataException("忽略规则应使用 Folder 节点。");
        var excluded = new HashSet<Change>();
        foreach (var node in Require(root, "Filter").Elements())
        {
            if (node.Name != "Exclude" || !Enum.TryParse<Change>(node.Value, out var action) || action == Change.Mixed || Enum.GetName(action) != node.Value)
                throw new InvalidDataException($"无法识别筛选条件：{node}");
            excluded.Add(action);
        }
        return new(name, Require(folders, "Source").Value, Require(folders, "Target").Value, compare,
            string.Join(Environment.NewLine, rules.Elements().Select(e => e.Value)), excluded);
    }

    /// <summary>读取指定文件中的任务。</summary>
    public static SyncConfiguration Load(string path) => FromXml(XmlFile.Read(path));

    /// <summary>写入完成后再替换已有任务文件。</summary>
    public void Save(string path) => XmlFile.Write(path, ToXml());
}

public static class XmlFile
{
    /// <summary>读取本地 XML，禁止外部文档类型。</summary>
    public static XElement Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XElement.Load(reader);
    }

    /// <summary>在同一目录写入临时文件后提交。</summary>
    public static void Write(string path, XElement root)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) root.Save(stream);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
