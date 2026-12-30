using System.Runtime.CompilerServices;

if (args is not ([] or ["--apply"]))
{
    Console.Error.WriteLine("用法：dotnet run --file Tools/OrganizeMediaFoundation.cs [-- --apply]");
    return 2;
}

var apply = args.Length == 1;
var root = GetRepositoryRoot();
const string mf = "Lib/DotNetCampus.MediaPlayer.MediaFoundation";
const string wpf = mf + ".Wpf";
(string From, string To)[] moves =
[
    ($"{mf}/Playback/MediaEngineSession.cs", $"{mf}/Playback/MediaEngine/MediaEngineSession.cs"),
    ($"{mf}/Playback/MfPlaySession.cs", $"{mf}/Playback/MfPlay/MfPlaySession.cs"),
    ($"{mf}/Playback/CompatibilityOpen.cs", $"{mf}/Compatibility/CompatibilityOpen.cs"),
    ($"{mf}/Playback/CompatibilitySource.cs", $"{mf}/Compatibility/CompatibilitySource.cs"),
    ($"{mf}/Playback/AnimatedGifReader.cs", $"{mf}/Compatibility/Gif/AnimatedGifReader.cs"),
    ($"{mf}/Interop/CompatibilityVideoWriter.cs", $"{mf}/Compatibility/Transcoding/CompatibilityVideoWriter.cs"),
    ($"{mf}/Interop/CompatibilityVideoWriter.Audio.cs", $"{mf}/Compatibility/Transcoding/CompatibilityVideoWriter.Audio.cs"),
    ($"{mf}/Playback/Spark/Checks/Program.cs", "Tests/SparkChecks/Program.cs"),
    ($"{mf}/Playback/Spark/Checks/SparkChecks.csproj", "Tests/SparkChecks/SparkChecks.csproj"),
    ($"{mf}/Playback/Spark/SparkContainer.cs", $"{mf}/Compatibility/Spark/SparkContainer.cs"),
    ($"{mf}/Playback/Spark/SparkDecoder.cs", $"{mf}/Compatibility/Spark/SparkDecoder.cs"),
    ($"{mf}/Playback/Spark/SparkCodes.cs", $"{mf}/Compatibility/Spark/SparkCodes.cs"),
    ($"{mf}/Playback/Spark/SparkConverter.cs", $"{mf}/Compatibility/Spark/SparkConverter.cs"),
    ($"{wpf}/Controls/D3DImageView.cs", $"{wpf}/D3DImage/D3DImageView.cs"),
    ($"{wpf}/Rendering/SharedVideoSurface.cs", $"{wpf}/D3DImage/SharedVideoSurface.cs"),
    ($"{wpf}/Controls/MediaFoundationView.cs", $"{wpf}/Hwnd/HwndView.cs")
];
string[] placeholders = [$"{mf}/Interop", $"{mf}/Playback", $"{wpf}/Controls", $"{wpf}/Rendering"];
string[] obsolete = [$"{mf}/Playback/Spark/Checks", $"{mf}/Playback/Spark", $"{wpf}/Controls", $"{wpf}/Rendering"];

try
{
    if (!File.Exists(Resolve("DotNetCampus.MediaPlayer.slnx")))
        throw new DirectoryNotFoundException($"找不到解决方案：{root}");

    Console.WriteLine($"{(apply ? "执行" : "预览")}：{root}");
    var pending = new List<(string From, string To)>();
    foreach (var (from, to) in moves)
    {
        var source = Resolve(from);
        var destination = Resolve(to);
        if (!File.Exists(source))
        {
            if (File.Exists(destination)) continue;
            throw new FileNotFoundException($"源和目标均不存在：{from} -> {to}", source);
        }
        if (Path.Exists(destination)) throw new IOException($"目标已存在，拒绝覆盖：{destination}");
        pending.Add((from, to));
    }

    var project = moves.Single(move => move.To.EndsWith("SparkChecks.csproj", StringComparison.Ordinal));
    var checks = File.Exists(Resolve(project.From)) ? project.From : project.To;
    if (File.ReadAllText(Resolve(checks)).Contains("Playback/Spark/", StringComparison.Ordinal))
        Console.WriteLine("注意：移动后独立检查工程 Tests/SparkChecks/SparkChecks.csproj 仍引用 Playback/Spark/，需另行调整为 Compatibility/Spark/。本工具不改文件内容。");

    foreach (var (from, to) in pending)
    {
        Console.WriteLine($"移动：{from} -> {to}");
        if (!apply) continue;
        var destination = Resolve(to);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(Resolve(from), destination);
    }

    foreach (var directory in placeholders)
    {
        var file = new FileInfo(Resolve($"{directory}/.gitkeep"));
        if (!file.Exists || file.Length != 0) continue;
        Console.WriteLine($"删除空占位文件：{directory}/.gitkeep");
        if (apply) file.Delete();
    }

    foreach (var directory in obsolete)
    {
        var path = Resolve(directory);
        if (!Directory.Exists(path)) continue;
        if (!apply) Console.WriteLine($"若为空则删除目录：{directory}");
        else if (!Directory.EnumerateFileSystemEntries(path).Any())
        {
            Directory.Delete(path);
            Console.WriteLine($"已删除空目录：{directory}");
        }
    }
    Console.WriteLine(apply ? $"已移动 {pending.Count} 个文件。" : $"计划移动 {pending.Count} 个文件，未执行任何变更。");
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error);
    return 1;
}

string Resolve(string relativePath) => Path.Combine(root, relativePath);

static string GetRepositoryRoot([CallerFilePath] string file = "") =>
    Path.GetFullPath("..", Path.GetDirectoryName(file)!);
