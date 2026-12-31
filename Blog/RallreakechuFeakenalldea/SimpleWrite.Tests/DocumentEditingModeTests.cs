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

    private static TextEditor CreateEditor(EditorModel model) =>
        new SimpleWriteMainViewModel().EditorViewModel.EnsureTextEditor(model);
}
