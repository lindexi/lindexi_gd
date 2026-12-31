using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes;

internal sealed class PlainTextDocumentEditingMode()
    : DocumentEditingMode("Plain Text", [".txt"])
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) => new PlainTextDocumentHighlighter(editor);
}
