using System.IO;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using FolderSync.Core;

namespace FolderSync;

internal sealed record WorkspaceFile(List<WorkItem> Tasks, int Active, double Width, bool Collapsed)
{
    internal static bool IsFileError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException or XmlException or JsonException;

    internal static WorkspaceFile Load(string path, string defaultName)
    {
        if (!File.Exists(path))
        {
            var initial = new SyncConfiguration(defaultName);
            var legacy = Path.Combine(Path.GetDirectoryName(path)!, "settings.json");
            if (File.Exists(legacy))
            {
                using var input = File.OpenRead(legacy);
                using var json = JsonDocument.Parse(input);
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = json.RootElement;
                    initial = initial with
                    {
                        Rules = root.TryGetProperty("Rules", out var rules) && rules.ValueKind == JsonValueKind.String ? rules.GetString() ?? "" : "",
                        CompareContent = root.TryGetProperty("CompareContent", out var compare) && compare.ValueKind == JsonValueKind.True
                    };
                }
            }
            return new([new(initial)], 0, 240, false);
        }
        var xml = XmlFile.Read(path);
        if (xml.Name != "Workspace" || (string?)xml.Attribute("Version") != "1") throw new InvalidDataException($"无法识别工作区：{path}");
        var tasks = new List<WorkItem>();
        foreach (var node in xml.Elements("Task"))
        {
            var file = (string?)node.Attribute("File");
            if (node.Element("FolderSync") is { } draft)
            {
                tasks.Add(new(SyncConfiguration.FromXml(draft), file, (string?)node.Attribute("Modified") == "true"));
            }
            else if (!string.IsNullOrEmpty(file))
            {
                try { tasks.Add(new(SyncConfiguration.Load(file), file)); }
                catch (Exception error) when (IsFileError(error))
                {
                    tasks.Add(new(new(Path.GetFileNameWithoutExtension(file)), file) { LoadError = error.Message });
                }
            }
            else throw new InvalidDataException($"工作区任务缺少文件路径或配置：{path}");
        }
        int.TryParse((string?)xml.Attribute("Active"), out var active);
        int.TryParse((string?)xml.Attribute("Width"), out var width);
        return new(tasks, Math.Clamp(active, 0, Math.Max(0, tasks.Count - 1)), Math.Clamp(width, 210, 480), (string?)xml.Attribute("Collapsed") == "true");
    }

    internal XElement Snapshot() => new("Workspace", new XAttribute("Version", 1), new XAttribute("Active", Active),
        new XAttribute("Width", (int)Width), new XAttribute("Collapsed", Collapsed),
        Tasks.Select(task => new XElement("Task", task.FilePath == null ? null : new XAttribute("File", task.FilePath),
            new XAttribute("Modified", task.Modified), task.Unsaved ? task.Configuration.ToXml() : null)));
}
