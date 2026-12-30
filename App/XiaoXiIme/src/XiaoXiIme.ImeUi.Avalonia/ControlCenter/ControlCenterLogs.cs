using System.Diagnostics;
using System.IO.Compression;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class ControlCenterLogs
{
    private static string LocalDirectory => LogDirectory(Environment.SpecialFolder.LocalApplicationData);
    private static string InstallationDirectory => Path.Combine(LogDirectory(Environment.SpecialFolder.CommonApplicationData), "Install");

    private static string LogDirectory(Environment.SpecialFolder folder)
    {
        var root = Environment.GetFolderPath(folder);
        if (!Path.IsPathFullyQualified(root)) throw new DirectoryNotFoundException($"无法定位日志根目录：{folder}");
        return Path.Combine(root, "XiaoXiIme", "Logs");
    }

    internal static void OpenDirectory() => Open(Directory.CreateDirectory(LocalDirectory).FullName);

    internal static void OpenLatest() => OpenLatest(LocalDirectory, "*.log");

    internal static void OpenInstallationLog() => OpenLatest(InstallationDirectory, "install-*.log");

    private static void OpenLatest(string directory, string pattern)
    {
        var latest = new DirectoryInfo(directory).EnumerateFiles(pattern).MaxBy(file => file.LastWriteTimeUtc);
        Open(latest?.FullName ?? throw new FileNotFoundException($"未找到日志：{Path.Combine(directory, pattern)}"));
    }

    private static void Open(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    internal static void WriteError(string operation, Exception error)
    {
        try
        {
            Directory.CreateDirectory(LocalDirectory);
            File.AppendAllText(Path.Combine(LocalDirectory, "ControlCenter.log"),
                $"{DateTimeOffset.Now:O} [ControlCenter][{operation}] Exception={error}{Environment.NewLine}");
        }
        catch (Exception loggingError) when (loggingError is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceError($"[ControlCenter][{operation}] Exception={error} LoggingError={loggingError}");
        }
    }

    internal static async Task CollectAsync(string destination)
    {
        if (!Path.GetExtension(destination).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"诊断包保存路径必须以 .zip 结尾：{destination}", nameof(destination));
        }

        var temporary = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await WriteArchiveAsync(temporary).ConfigureAwait(false);
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                WriteError("DeleteTemporaryArchive", cleanupError);
            }
            throw;
        }
    }

    private static async Task WriteArchiveAsync(string path)
    {
        var logs = new[] { LocalDirectory, InstallationDirectory }
            .Where(Directory.Exists)
            .SelectMany(directory => new DirectoryInfo(directory).EnumerateFiles("*.log*"))
            .Where(file => file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                           file.Name.EndsWith(".log.1", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (logs.Length == 0) throw new FileNotFoundException($"没有可收集的日志：{LocalDirectory}、{InstallationDirectory}。");

        await using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in logs)
        {
            await using var source = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = archive.CreateEntry($"{file.Directory?.Name}/{file.Name}");
            await using var destination = await entry.OpenAsync().ConfigureAwait(false);
            await source.CopyToAsync(destination).ConfigureAwait(false);
        }
    }
}
