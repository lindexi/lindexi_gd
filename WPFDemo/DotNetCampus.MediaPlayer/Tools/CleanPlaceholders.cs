using System.Runtime.CompilerServices;

if (args is not ([] or ["--apply"]))
{
    Console.Error.WriteLine("用法：dotnet run --file Tools/CleanPlaceholders.cs [-- --apply]");
    return 2;
}

var root = Path.GetFullPath("..", ToolsDirectory());
var apply = args.Length == 1;
string[] folders =
[
    "Lib/DotNetCampus.MediaPlayer.Wpf/Controls",
    "Lib/DotNetCampus.MediaPlayer.Wpf/Playback",
    "Lib/DotNetCampus.MediaPlayer.Wpf/Subtitles",
    "Lib/DotNetCampus.MediaPlayer.Wpf/Themes",
    "Lib/DotNetCampus.MediaPlayer.WpfFFmpeg/Audio",
    "Lib/DotNetCampus.MediaPlayer.WpfFFmpeg/Decoding",
    "Lib/DotNetCampus.MediaPlayer.WpfFFmpeg/Interop",
    "Lib/DotNetCampus.MediaPlayer.WpfFFmpeg/Playback",
    "Lib/DotNetCampus.MediaPlayer.WpfFFmpeg/Rendering",
    "Docs/Development",
    "Docs/Research"
];

try
{
    if (!File.Exists(Path.Combine(root, "DotNetCampus.MediaPlayer.slnx")))
        throw new DirectoryNotFoundException($"找不到播放器解决方案：{root}");

    var moves = new List<(string Source, string Target)>();
    foreach (var demo in new[] { "FFmpegDemo", "WpfDemo", "MediaFoundationDemo" })
    {
        var directory = Path.Combine(root, "Demo", demo);
        var from = demo == "MediaFoundationDemo" ? Path.Combine(root, "Demo", "Shared", "Localizations") : directory;
        foreach (var name in new[] { "zh-Hans.toml", "en.toml" })
        {
            var source = Path.Combine(from, name);
            var target = Path.Combine(directory, "Localizations", name);
            if (!File.Exists(source))
            {
                if (File.Exists(target)) continue;
                throw new FileNotFoundException($"缺少语言资源：{source}", source);
            }
            if (Path.Exists(target)) throw new IOException($"拒绝覆盖已有资源：{target}");
            moves.Add((source, target));
        }
    }

    foreach (var (source, target) in moves)
    {
        Console.WriteLine($"{(apply ? "移动" : "预览")}：{source} -> {target}");
        if (!apply) continue;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target);
    }

    var shared = Path.Combine(root, "Demo", "Shared", "Localizations");
    if (apply && Directory.Exists(shared) && !Directory.EnumerateFileSystemEntries(shared).Any())
        Directory.Delete(shared);

    foreach (var folder in folders)
    {
        var directory = new DirectoryInfo(Path.Combine(root, folder));
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
        var marker = new FileInfo(Path.Combine(directory.FullName, ".gitkeep"));
        if (!marker.Exists || marker.Length != 0) continue;
        Console.WriteLine($"{(apply ? "删除" : "预览")}：{folder}/.gitkeep");
        if (!apply) continue;
        marker.Delete();
        if (!directory.EnumerateFileSystemInfos().Any()) directory.Delete();
    }
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error);
    return 1;
}

static string ToolsDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
