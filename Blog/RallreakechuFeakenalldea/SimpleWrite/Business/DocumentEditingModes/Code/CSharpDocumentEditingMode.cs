using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Code;

internal sealed class CSharpDocumentEditingMode : DocumentEditingMode
{
    internal CSharpDocumentEditingMode() : base("C#", [".cs", ".csx"])
    {
        Comments = CommentStrategy.Slash;
    }

    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) => new CSharpDocumentHighlighter(editor);
}
