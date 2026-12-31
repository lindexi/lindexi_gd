using ColorCode.Common;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

namespace SimpleWrite.Business.DocumentEditingModes.Xml;

internal sealed class XmlDocumentEditingMode : DocumentEditingMode
{
    internal XmlDocumentEditingMode() : base("XML", [".xml", ".xaml", ".axaml", ".svg", ".csproj", ".slnx"])
    {
        AutoIndentStrategy = new XmlAutoIndentStrategy();
        Comments = CommentStrategy.Markup;
    }

    internal override IDocumentHighlighter CreateHighlighter(TextEditor editor) =>
        new OtherCodeDocumentHighlighter(editor, LanguageId.Xml);
}
