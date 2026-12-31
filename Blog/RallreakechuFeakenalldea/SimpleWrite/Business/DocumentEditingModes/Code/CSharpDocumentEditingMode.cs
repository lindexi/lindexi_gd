using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Code;

internal sealed class CSharpDocumentEditingMode()
    : DocumentEditingMode("C#", [".cs", ".csx"])
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) => new CSharpDocumentHighlighter(editor);
}
