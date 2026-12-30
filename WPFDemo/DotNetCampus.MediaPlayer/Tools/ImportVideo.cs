using System.Runtime.CompilerServices;

if (args is not [var input] || string.IsNullOrWhiteSpace(input))
{
    Console.Error.WriteLine("用法：dotnet run --file Tools/ImportVideo.cs -- <视频文件路径>");
    return 2;
}

try
{
    var source = Path.GetFullPath(input);
    var directory = Path.GetFullPath(Path.Combine(ToolsDirectory(), "..", "Assets", "Video"));
    var destination = Path.Combine(directory, Path.GetFileName(source));
    Directory.CreateDirectory(directory);
    File.Copy(source, destination, overwrite: false);
    Console.WriteLine($"已复制到 {destination}");
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine($"导入视频失败：{input}。{error.Message}");
    return 1;
}

static string ToolsDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
