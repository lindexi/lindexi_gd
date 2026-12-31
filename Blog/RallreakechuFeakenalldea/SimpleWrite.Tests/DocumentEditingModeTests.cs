using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;

using LightTextEditorPlus;
using LightTextEditorPlus.Document;
using LightTextEditorPlus.Highlighters;

using SimpleWrite.Models;
using SimpleWrite.ViewModels;

using Xunit;

namespace SimpleWrite.Tests;

public class DocumentEditingModeTests
{
    [AvaloniaTheory]
    [InlineData("notes.txt")]
    [InlineData("notes.unknown")]
    [InlineData("README")]
    public void UnrecognizedFilesKeepHeadingTextPlain(string name)
    {
        var editor = CreateEditor(new EditorModel { FileInfo = new FileInfo(name) });
        editor.AppendText("# Heading");
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

        Assert.All(editor.GetRunPropertyRange(editor.GetAllDocumentSelection()), property =>
            Assert.Equal(editor.StyleRunProperty, property, SkiaTextRunPropertyEqualityComparers.IgnoreRenderPropertyComparer));
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("notes.MD")]
    [InlineData("notes.markdown")]
    public void NewAndMarkdownDocumentsUseMarkdownHighlighting(string? name)
    {
        var editor = CreateEditor(name is null ? new EditorModel() : new EditorModel { FileInfo = new FileInfo(name) });
        var expected = CreateEditor(new EditorModel { FileInfo = new FileInfo("notes.txt") });
        editor.AppendText("# Heading");
        expected.AppendText(editor.Text);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);
        new MarkdownDocumentHighlighter(expected).ApplyHighlight(expected.Text);

        Assert.Equal(expected.GetRunPropertyRange(expected.GetAllDocumentSelection()),
            editor.GetRunPropertyRange(editor.GetAllDocumentSelection()),
            SkiaTextRunPropertyEqualityComparers.IgnoreRenderPropertyComparer);
    }

    [AvaloniaTheory]
    [InlineData("view.axaml", "    ")]
    [InlineData("page.HTML", "    ")]
    [InlineData("notes.txt", "")]
    public void EnterUsesTheDocumentsIndentationStrategy(string name, string indent)
    {
        var editor = CreateEditor(new EditorModel { FileInfo = new FileInfo(name) });
        var window = new Window { Content = editor };
        try
        {
            window.Show();
            editor.Focus();
            editor.AppendText("<Grid>");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

            Assert.Equal("<Grid>\n" + indent, editor.Text.ReplaceLineEndings("\n"));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("view.axaml", "  <Grid/>", "  <!-- <Grid/> -->")]
    [InlineData("page.html", "text", "<!-- text -->")]
    [InlineData("notes.md", "title", "<!-- title -->")]
    [InlineData("style.css", "body {}", "/* body {} */")]
    [InlineData("app.cs", "  x();", "  // x();")]
    [InlineData("app.ts", "// x();", "x();")]
    [InlineData("app.py", "pass", "# pass")]
    [InlineData("query.sql", "SELECT 1", "-- SELECT 1")]
    [InlineData("file.xml", "a--b", "a--b")]
    [InlineData("file.json", "{}", "{}")]
    [InlineData("file.txt", "abc", "abc")]
    public void ControlSlashUsesTheCurrentDocumentMode(string name, string text, string expected)
    {
        WithEditor(name, text, (editor, window) =>
        {
            ToggleComment(window);
            Assert.Equal(expected, editor.Text);
        });
    }

    [AvaloniaTheory]
    [InlineData("app.cs", "// one\n\n  // two")]
    [InlineData("view.xml", "<!-- one\n\n  two -->")]
    public void ControlSlashCommentsSelectedLines(string name, string expected)
    {
        WithEditor(name, "one\n\n  two", (editor, window) =>
        {
            editor.CurrentSelection = editor.GetAllDocumentSelection();
            ToggleComment(window);
            Assert.Equal(expected, editor.Text.ReplaceLineEndings("\n"));
        });
    }

    [AvaloniaTheory]
    [InlineData("app.cs")]
    [InlineData("view.xml")]
    public void SecondControlSlashRestoresSelectedText(string name)
    {
        const string text = "one\n  two";
        WithEditor(name, text, (editor, window) =>
        {
            editor.CurrentSelection = editor.GetAllDocumentSelection();
            ToggleComment(window);
            ToggleComment(window);
            Assert.Equal(text, editor.Text.ReplaceLineEndings("\n"));
        });
    }

    [AvaloniaFact]
    public void ControlSlashRemovesTheContainingMultilineComment()
    {
        WithEditor("view.xml", "<a><!-- first\nsecond\nthird --></a>", (editor, window) =>
        {
            editor.CurrentCaretOffset = new LightTextEditorPlus.Core.Carets.CaretOffset(16);
            ToggleComment(window);
            Assert.Equal("<a>first\nsecond\nthird</a>", editor.Text.ReplaceLineEndings("\n"));
        });
    }

    [AvaloniaFact]
    public void ControlSlashIsOneUndoStep()
    {
        WithEditor("app.cs", "one\ntwo", (editor, window) =>
        {
            editor.CurrentSelection = editor.GetAllDocumentSelection();
            ToggleComment(window);
            editor.TextEditorCore.UndoRedoProvider.Undo();
            Assert.Equal("one\ntwo", editor.Text.ReplaceLineEndings("\n"));
        });
    }

    private static void ToggleComment(Window window)
    {
        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.Slash, RawInputModifiers.Control);
    }

    private static void WithEditor(string name, string text, Action<TextEditor, Window> action)
    {
        var editor = CreateEditor(new EditorModel { FileInfo = new FileInfo(name) });
        var window = new Window { Content = editor };
        try
        {
            window.Show();
            editor.Focus();
            editor.AppendText(text);
            action(editor, window);
        }
        finally
        {
            window.Close();
        }
    }

    private static TextEditor CreateEditor(EditorModel model) =>
        new SimpleWriteMainViewModel().EditorViewModel.EnsureTextEditor(model);
}
