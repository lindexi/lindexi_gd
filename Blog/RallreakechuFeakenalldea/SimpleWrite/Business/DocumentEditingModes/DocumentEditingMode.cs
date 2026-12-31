using System;
using System.Collections.Generic;
using System.Linq;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

using SimpleWrite.Business.ShortcutManagers;
using SimpleWrite.Business.TextEditors.AutoIndentStrategies;
using SimpleWrite.Business.TextEditors.PasteStrategies;

namespace SimpleWrite.Business.DocumentEditingModes;

internal abstract class DocumentEditingMode
{
    private static readonly IAutoIndentStrategy DefaultAutoIndentStrategy = new LeadingWhitespaceAutoIndentStrategy();

    protected DocumentEditingMode(string name, IReadOnlyList<string> extensions,
        IAutoIndentStrategy? autoIndentStrategy = null, IPasteStrategy? pasteStrategy = null)
    {
        Name = name;
        Extensions = extensions;
        AutoIndentStrategy = autoIndentStrategy ?? DefaultAutoIndentStrategy;
        PasteStrategy = pasteStrategy;
    }

    internal string Name { get; }

    internal IReadOnlyList<string> Extensions { get; }

    internal IAutoIndentStrategy AutoIndentStrategy { get; }

    internal IPasteStrategy? PasteStrategy { get; }

    internal ShortcutManager Shortcuts { get; } = new();

    internal bool IsMatch(string extension) => Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    internal abstract IDocumentHighlighter CreateHighlighter(TextEditor editor);
}
