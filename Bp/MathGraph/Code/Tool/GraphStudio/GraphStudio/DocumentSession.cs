using System.IO;
using System.Text.Json;

namespace GraphStudio;

internal sealed class DocumentSession
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true
    };

    internal GraphDocument Document { get; private set; } = new();
    internal string? Path { get; private set; }
    internal bool IsDirty { get; set; }

    internal void New() => (Document, Path, IsDirty) = (new(), null, false);

    internal void Open(string path)
    {
        GraphDocument document;
        using (var stream = File.OpenRead(path))
            document = GraphDocument.Restore(JsonSerializer.Deserialize<GraphData>(stream, Options));
        (Document, Path, IsDirty) = (document, path, false);
    }

    internal void Save(string path)
    {
        var temporary = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? ".", $".graphstudio-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, Document.Snapshot(), Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            (Path, IsDirty) = (path, false);
        }
        catch (Exception error) when (created && IsFileError(error))
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (IsFileError(cleanup))
            {
                throw new IOException(Strings.Format("SaveCleanupFailed", temporary, error.Message, cleanup.Message), new AggregateException(error, cleanup));
            }
            throw;
        }
    }

    internal static bool IsFileError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or System.Security.SecurityException or ArgumentException or NotSupportedException;
}
