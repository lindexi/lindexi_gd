using SimpleWrite.Business.DocumentEditingModes.Code;
using SimpleWrite.Business.DocumentEditingModes.Markdown;
using SimpleWrite.Business.DocumentEditingModes.Xml;

namespace SimpleWrite.Business.DocumentEditingModes;

internal static class DocumentEditingModeSelector
{
    internal static DocumentEditingMode Default { get; } = new MarkdownDocumentEditingMode();

    private static readonly PlainTextDocumentEditingMode PlainTextMode = new();

    private static readonly DocumentEditingMode[] Modes =
    [
        Default,
        new XmlDocumentEditingMode(),
        .. CodeDocumentEditingModes.All,
    ];

    internal static DocumentEditingMode FromExtension(string extension)
    {
        foreach (var mode in Modes)
        {
            if (mode.IsMatch(extension))
            {
                return mode;
            }
        }

        return PlainTextMode;
    }
}
