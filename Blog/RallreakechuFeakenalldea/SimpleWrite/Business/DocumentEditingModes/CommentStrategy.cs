using System;
using System.Linq;

using LightTextEditorPlus;
using LightTextEditorPlus.Core;
using LightTextEditorPlus.Core.Carets;

namespace SimpleWrite.Business.DocumentEditingModes;

internal abstract class CommentStrategy
{
    internal static CommentStrategy Slash { get; } = new LineCommentStrategy("//");
    internal static CommentStrategy Hash { get; } = new LineCommentStrategy("#");
    internal static CommentStrategy Markup { get; } = new BlockCommentStrategy("<!--", "-->", "--");

    internal abstract void Toggle(TextEditor editor);

    protected static Selection GetLines(TextEditor editor, Selection selection)
    {
        var core = editor.TextEditorCore;
        var first = core.GetParagraphSelection(core.DocumentManager.GetParagraph(selection.FrontOffset));
        if (selection.IsEmpty)
        {
            return first;
        }

        // 选区恰好到下一行行首时，不处理下一行。
        var lastChar = new CaretOffset(selection.BehindOffset.Offset - 1);
        var last = core.GetParagraphSelection(core.DocumentManager.GetParagraph(lastChar));
        return new Selection(first.FrontOffset, last.BehindOffset);
    }

    protected static void Replace(TextEditor editor, Selection range, string text, int markerColumn, int prefixDelta)
    {
        var original = editor.CurrentSelection;
        editor.EditAndReplace(text, range);
        var end = editor.CurrentCaretOffset;
        if (!original.IsEmpty)
        {
            editor.CurrentSelection = original.StartOffset.Offset > original.EndOffset.Offset
                ? new Selection(end, range.FrontOffset)
                : new Selection(range.FrontOffset, end);
            return;
        }

        var offset = original.FrontOffset.Offset;
        int marker = range.FrontOffset.Offset + markerColumn;
        if (offset >= marker)
        {
            offset = Math.Max(marker, offset + prefixDelta);
        }

        editor.CurrentCaretOffset = new CaretOffset(Math.Min(offset, end.Offset));
    }
}

internal sealed class LineCommentStrategy(string prefix) : CommentStrategy
{
    internal override void Toggle(TextEditor editor)
    {
        var range = GetLines(editor, editor.CurrentSelection);
        var lines = editor.TextEditorCore.GetText(range).ReplaceLineEndings("\n").Split('\n');
        bool remove = lines.All(line => string.IsNullOrWhiteSpace(line) ||
            line.TrimStart().StartsWith(prefix, StringComparison.Ordinal));
        int markerColumn = 0;
        int prefixDelta = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var content = line.AsSpan().TrimStart();
            if (content.IsEmpty)
            {
                continue;
            }

            int column = line.Length - content.Length;
            if (remove)
            {
                int count = prefix.Length + (content[prefix.Length..].StartsWith(" ") ? 1 : 0);
                lines[i] = line.Remove(column, count);
                prefixDelta = -count;
            }
            else
            {
                lines[i] = line.Insert(column, prefix + " ");
                prefixDelta = prefix.Length + 1;
            }
            markerColumn = column;
        }

        if (prefixDelta != 0)
        {
            Replace(editor, range, string.Join('\n', lines), markerColumn, prefixDelta);
        }
    }
}

internal sealed class BlockCommentStrategy(string open, string close, string forbidden) : CommentStrategy
{
    internal override void Toggle(TextEditor editor)
    {
        var selection = editor.CurrentSelection;
        var range = selection.IsEmpty ? GetLines(editor, selection) : selection;
        var core = editor.TextEditorCore;
        var before = core.GetText(new Selection(new CaretOffset(0), selection.FrontOffset));
        int opening = before.LastIndexOf(open, StringComparison.Ordinal);
        if (opening > before.LastIndexOf(close, StringComparison.Ordinal))
        {
            // 光标可能在多行注释中间，不能只检查当前行。
            var after = core.GetText(new Selection(selection.FrontOffset, editor.GetAllDocumentSelection().BehindOffset));
            int closing = after.IndexOf(close, StringComparison.Ordinal);
            if (closing < 0)
            {
                return;
            }

            int startOffset = core.CreateDocumentOffsetFromUtf16Index(before, opening);
            int endOffset = selection.FrontOffset.Offset + core.CreateDocumentOffsetFromUtf16Index(after, closing + close.Length).Offset;
            if (selection.BehindOffset.Offset > endOffset)
            {
                return;
            }

            range = new Selection(new CaretOffset(startOffset), new CaretOffset(endOffset));
        }
        string text = editor.TextEditorCore.GetText(range);
        string content = text.Trim();
        if (content.Length == 0)
        {
            return;
        }

        int start = text.Length - text.TrimStart().Length;
        int delta;
        string replacement;
        if (content.Length >= open.Length + close.Length && content.StartsWith(open, StringComparison.Ordinal)
            && content.EndsWith(close, StringComparison.Ordinal))
        {
            var body = content[open.Length..^close.Length];
            if (body.Contains(forbidden, StringComparison.Ordinal))
            {
                return;
            }

            bool padded = body.Length >= 2 && body[0] == ' ' && body[^1] == ' ';
            replacement = padded ? body[1..^1] : body;
            delta = -open.Length - (padded ? 1 : 0);
        }
        else
        {
            if (content.Contains(forbidden, StringComparison.Ordinal) || content.Contains(open, StringComparison.Ordinal))
            {
                return;
            }

            replacement = $"{open} {content} {close}";
            delta = open.Length + 1;
        }

        Replace(editor, range, text[..start] + replacement + text[(start + content.Length)..], start, delta);
    }
}
