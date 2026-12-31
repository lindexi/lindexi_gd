using System;
using System.Collections.Generic;
using System.Linq;

using LightTextEditorPlus;
using LightTextEditorPlus.Highlighters;

using SimpleWrite.Business.ShortcutManagers;
using SimpleWrite.Business.TextEditors.AutoIndentStrategies;
using SimpleWrite.Business.TextEditors.PasteStrategies;

namespace SimpleWrite.Business.DocumentEditingModes;

internal abstract class DocumentEditingMode(string name, IReadOnlyList<string> extensions)
{
    private static readonly IAutoIndentStrategy DefaultAutoIndentStrategy = new LeadingWhitespaceAutoIndentStrategy();

    internal string Name { get; } = name;

    internal IReadOnlyList<string> Extensions { get; } = extensions;

    internal IAutoIndentStrategy AutoIndentStrategy { get; init; } = DefaultAutoIndentStrategy;

    internal IPasteStrategy? PasteStrategy { get; init; }

    internal CommentStrategy? Comments { get; init; }

    internal ShortcutManager Shortcuts { get; } = new();

    internal bool IsMatch(string extension) => Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

    internal abstract IDocumentHighlighter CreateHighlighter(TextEditor editor);
}
