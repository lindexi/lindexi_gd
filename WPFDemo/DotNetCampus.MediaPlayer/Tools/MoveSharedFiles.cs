using System.Runtime.CompilerServices;

var root = Path.GetFullPath("..", GetToolsDirectory());
var demo = Path.Combine(root, "Demo");
var spark = Path.Combine(root, "Lib", "DotNetCampus.MediaPlayer.MediaFoundation", "Playback", "Spark");
var tests = Path.Combine(root, "Tests", "SparkChecks");
try
{
    foreach (var name in new[] { "SessionLog.cs", "Themes/Controls.xaml" })
    {
        var oldPath = Path.Combine(demo, "FFmpegDemo", name);
        if (!File.Exists(oldPath)) continue;
        var shared = Path.Combine(demo, "Shared", name);
        var original = File.ReadAllText(oldPath).Replace("namespace FFmpegDemo;", "namespace MediaPlayerDemo;");
        if (original.ReplaceLineEndings() != File.ReadAllText(shared).ReplaceLineEndings())
            throw new IOException($"内容有差异，保留原文件：{oldPath}");
        File.Delete(oldPath);
        Console.WriteLine($"已移除重复文件：{oldPath}");
    }

    var project = Path.Combine(demo, "FFmpegDemo", "FFmpegDemo.csproj");
    var text = File.ReadAllText(project);
    var updated = string.Join(Environment.NewLine, text.ReplaceLineEndings("\n").Split('\n').Where(line =>
        line.Trim() is not ("<Compile Remove=\"SessionLog.cs\" />" or "<Page Remove=\"Themes/Controls.xaml\" />")));
    if (text != updated) File.WriteAllText(project, updated);

    var checks = Path.Combine(spark, "Checks");
    if (Directory.Exists(checks))
    {
        Directory.Move(checks, tests);
        Console.WriteLine($"已移动到：{tests}");
    }
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(error);
    return 1;
}

static string GetToolsDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
