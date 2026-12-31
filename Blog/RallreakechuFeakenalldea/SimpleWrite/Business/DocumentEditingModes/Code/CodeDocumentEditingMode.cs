using System.Collections.Generic;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Code;

internal sealed class CodeDocumentEditingMode(
    string name, string languageId, IReadOnlyList<string> extensions)
    : DocumentEditingMode(name, extensions)
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) =>
        new OtherCodeDocumentHighlighter(editor, languageId);
}
