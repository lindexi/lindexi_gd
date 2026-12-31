using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Markdown;

internal sealed class MarkdownDocumentEditingMode()
    : DocumentEditingMode("Markdown", [".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdtxt"],
        pasteStrategy: new MarkdownPasteStrategy())
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) => new MarkdownDocumentHighlighter(editor);
}
