using ColorCode.Common;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Xml;

internal sealed class XmlDocumentEditingMode()
    : DocumentEditingMode("XML", [".xml", ".xaml", ".axaml", ".svg", ".csproj", ".slnx"], new XmlAutoIndentStrategy())
{
    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) =>
        new OtherCodeDocumentHighlighter(editor, LanguageId.Xml);
}
