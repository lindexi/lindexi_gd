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

    private readonly Stack<GraphData> _undo = [];
    private readonly Stack<GraphData> _redo = [];
    private GraphData _current;
    private GraphData _saved;

    internal DocumentSession() => _current = _saved = Document.Snapshot();

    internal GraphDocument Document { get; private set; } = new();
    internal string? Path { get; private set; }
    internal bool IsDirty => !ReferenceEquals(_current, _saved);
    internal bool CanUndo => _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;

    internal void New() => Reset(new(), null);

    private void Reset(GraphDocument document, string? path)
    {
        (Document, Path) = (document, path);
        _current = _saved = document.Snapshot();
        _undo.Clear();
        _redo.Clear();
    }

    internal void Commit()
    {
        var next = Document.Snapshot();
        if (_current.Naming == next.Naming && _current.Vertices.SequenceEqual(next.Vertices) &&
            _current.Edges.SequenceEqual(next.Edges) && _current.Texts!.SequenceEqual(next.Texts!)) return;
        _undo.Push(_current);
        _current = next;
        _redo.Clear();
    }

    internal bool Undo() => Navigate(_undo, _redo);
    internal bool Redo() => Navigate(_redo, _undo);

    private bool Navigate(Stack<GraphData> source, Stack<GraphData> destination)
    {
        if (!source.TryPop(out var next)) return false;
        destination.Push(_current);
        _current = next;
        Document = GraphDocument.Restore(next);
        return true;
    }

    internal void Open(string path)
    {
        GraphDocument document;
        using (var stream = File.OpenRead(path))
            document = GraphDocument.Restore(JsonSerializer.Deserialize<GraphData>(stream, Options));
        Reset(document, path);
    }

    internal void Save(string path)
    {
        Commit();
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
            (Path, _saved) = (path, _current);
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
