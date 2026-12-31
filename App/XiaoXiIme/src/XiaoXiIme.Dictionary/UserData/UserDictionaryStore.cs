using System.Text.Json;

namespace XiaoXiIme.Dictionary;

/// <summary>
/// Loads and atomically saves the user dictionary independently from the system package.
/// </summary>
public static class UserDictionaryStore
{
    private const int FormatVersion = 1;
    private const int MaxFileLength = 16 * 1024 * 1024;
    private const int MaxEntryCount = 100_000;

    /// <summary>
    /// Loads a user dictionary file, isolating invalid files for later diagnosis.
    /// </summary>
    public static UserDictionaryLoadResult Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("加载用户词库时，文件路径不能为空。", nameof(path));
        }

        var fullPath = Path.GetFullPath(path);
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > MaxFileLength)
            {
                throw new InvalidDataException($"用户词库文件“{fullPath}”为空或超过 {MaxFileLength} 字节。");
            }

            var document = JsonSerializer.Deserialize
                (stream, UserDictionaryJsonSerializerContext.Default.UserDictionaryDocument);
            if (document is null || document.FormatVersion != FormatVersion || document.Entries is null ||
                document.Entries.Length > MaxEntryCount)
            {
                throw new InvalidDataException($"用户词库“{fullPath}”格式无效、版本不受支持或词条数超过 {MaxEntryCount}。");
            }

            if (document.Entries.Any
                (entry =>
                    string.IsNullOrWhiteSpace(entry.Text) ||
                    string.IsNullOrWhiteSpace(entry.Reading) ||
                    entry.SelectionCount <= 0
                ))
            {
                throw new InvalidDataException($"用户词库“{fullPath}”中存在文本或读音为空、选择次数非正的无效词条。");
            }

            return new UserDictionaryLoadResult(document.Entries, null, null);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new UserDictionaryLoadResult([], null, null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            var isolatedPath = IsolateCorruptFile(fullPath);
            return new UserDictionaryLoadResult([], exception.Message, isolatedPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new UserDictionaryLoadResult([], exception.Message, null);
        }
    }

    /// <summary>
    /// Atomically saves a stable snapshot without replacing the old file until the new file is flushed.
    /// </summary>
    public static void Save(string path, IReadOnlyList<UserDictionaryEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("保存用户词库时，文件路径不能为空。", nameof(path));
        }

        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MaxEntryCount)
        {
            throw new ArgumentOutOfRangeException
                (nameof(entries), $"保存用户词库时，词条数不能超过 {MaxEntryCount}。");
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName
            (fullPath) ?? throw new ArgumentException($"无法确定用户词库文件“{fullPath}”的父目录。", nameof(path));
        Directory.CreateDirectory(directory);
        var temporaryPath = fullPath + $".{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize
                (
                    stream,
                    new UserDictionaryDocument(FormatVersion, entries.ToArray()),
                    UserDictionaryJsonSerializerContext.Default.UserDictionaryDocument
                );
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    /// <summary>Writes a cancellable temporary file and replaces the destination only after a successful flush.</summary>
    public static async Task SaveAsync
        (string path, IReadOnlyList<UserDictionaryEntry> entries, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("保存用户词库时，文件路径不能为空。", nameof(path));
        }

        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MaxEntryCount)
        {
            throw new ArgumentOutOfRangeException
                (nameof(entries), $"保存用户词库时，词条数不能超过 {MaxEntryCount}。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporaryPath = fullPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream
                         (
                             temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             4096, FileOptions.Asynchronous | FileOptions.WriteThrough
                         ))
            {
                await JsonSerializer.SerializeAsync
                (
                    stream, new UserDictionaryDocument(FormatVersion, entries.ToArray()),
                    UserDictionaryJsonSerializerContext.Default.UserDictionaryDocument, cancellationToken
                ).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string? IsolateCorruptFile(string path)
    {
        try
        {
            var isolatedPath = path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(path, isolatedPath);
            return isolatedPath;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal sealed record UserDictionaryDocument(int FormatVersion, UserDictionaryEntry[] Entries);
}