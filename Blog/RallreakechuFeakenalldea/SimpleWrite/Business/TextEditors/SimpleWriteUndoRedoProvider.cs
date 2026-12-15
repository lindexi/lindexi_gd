using System;
using System.Collections.Generic;

using LightTextEditorPlus.Core.Document.DocumentEventArgs;
using LightTextEditorPlus.Core.Document.UndoRedo;

namespace SimpleWrite.Business.TextEditors;

internal sealed class SimpleWriteUndoRedoProvider : ITextEditorUndoRedoProvider
{
    private readonly SimpleWriteTextEditor _editor;
    private readonly Stack<ITextOperation> _undoStack = new();
    private readonly Stack<ITextOperation> _redoStack = new();
    private bool _isChangingText;

    internal SimpleWriteUndoRedoProvider(SimpleWriteTextEditor editor)
    {
        _editor = editor;
        editor.TextEditorCore.DocumentChanging += OnDocumentChanging;
        editor.TextEditorCore.DocumentChanged += OnDocumentChanged;
    }

    private void OnDocumentChanging(object? sender, EventArgs args)
    {
        _isChangingText = args is DocumentChangeEventArgs { DocumentChangeKind: DocumentChangeKind.Text };
    }

    private void OnDocumentChanged(object? sender, EventArgs args)
    {
        _isChangingText = false;
    }

    /// <inheritdoc />
    public void Insert(ITextOperation textOperation)
    {
        // Style changes can also produce TextChangeOperation; only the document notification distinguishes them.
        if (_isChangingText && textOperation is TextChangeOperation)
        {
            _undoStack.Push(textOperation);
            _redoStack.Clear();
        }
    }

    /// <inheritdoc />
    public void Undo() => Replay(_undoStack, _redoStack, undo: true);

    /// <inheritdoc />
    public void Redo() => Replay(_redoStack, _undoStack, undo: false);

    internal void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }

    private void Replay(Stack<ITextOperation> source, Stack<ITextOperation> destination, bool undo)
    {
        if (!source.TryPeek(out var operation))
        {
            return;
        }

        if (undo)
        {
            operation.Undo();
        }
        else
        {
            operation.Redo();
        }

        source.Pop();
        destination.Push(operation);
        _editor.RefreshMarkdownHighlight();
    }
}
