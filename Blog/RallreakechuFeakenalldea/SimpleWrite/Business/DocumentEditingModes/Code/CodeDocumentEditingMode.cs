using System.Collections.Generic;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

using SimpleWrite.Business.TextEditors.AutoIndentStrategies;

namespace SimpleWrite.Business.DocumentEditingModes.Code;

internal sealed class CodeDocumentEditingMode(
    string name, string languageId, IReadOnlyList<string> extensions, IAutoIndentStrategy? autoIndentStrategy = null)
    : DocumentEditingMode(name, extensions, autoIndentStrategy)
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) =>
        new OtherCodeDocumentHighlighter(editor, languageId);
}
