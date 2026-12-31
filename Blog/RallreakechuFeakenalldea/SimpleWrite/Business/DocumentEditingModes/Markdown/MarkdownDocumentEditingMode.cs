using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Markdown;

internal sealed class MarkdownDocumentEditingMode : DocumentEditingMode
{
    internal MarkdownDocumentEditingMode() : base("Markdown", [".md", ".markdown", ".mdown", ".mkd", ".mkdn", ".mdtxt"])
    {
        PasteStrategy = new MarkdownPasteStrategy();
        Comments = CommentStrategy.Markup;
    }

    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) => new MarkdownDocumentHighlighter(editor);
}
