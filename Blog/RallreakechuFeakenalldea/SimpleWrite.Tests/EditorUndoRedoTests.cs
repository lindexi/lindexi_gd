using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;

using LightTextEditorPlus;
using LightTextEditorPlus.Core.Carets;
using LightTextEditorPlus.Document;
using LightTextEditorPlus.Highlighters;

using SimpleWrite.Models;
using SimpleWrite.ViewModels;

using Xunit;
using Xunit.Abstractions;

namespace SimpleWrite.Tests;

public class EditorUndoRedoTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public void StyleChangeDoesNotUseUpAnUndoStep()
    {
        var editor = CreateEditor();
        editor.AppendText("abc");
        editor.EditAndReplace("d", new Selection(new CaretOffset(1), 1));
        ApplyStyle(editor);

        editor.TextEditorCore.UndoRedoProvider.Undo();

        Assert.Equal("abc", editor.Text);
    }

    [AvaloniaFact]
    public void StyleChangeDoesNotClearRedo()
    {
        var editor = CreateEditor();
        editor.AppendText("abc");
        editor.AppendText("d");
        var history = editor.TextEditorCore.UndoRedoProvider;
        history.Undo();
        ApplyStyle(editor);

        history.Redo();

        Assert.Equal("abcd", editor.Text);
    }

    [AvaloniaFact]
    public void NewTextEditClearsRedo()
    {
        var editor = CreateEditor();
        editor.AppendText("abc");
        editor.AppendText("d");
        var history = editor.TextEditorCore.UndoRedoProvider;
        history.Undo();
        editor.AppendText("e");

        history.Redo();

        Assert.Equal("abce", editor.Text);
    }

    [AvaloniaFact]
    public void KeyboardUndoAndRedoEachMarkdownEditAcrossHighlightPasses()
    {
        const string original = "# Title\n\nhttps://example.com\n\n```csharp\nvar n = 42;\n```";
        const string withHeadingEdit = "# Heading\n\nhttps://example.com\n\n```csharp\nvar n = 42;\n```";
        const string withLinkEdit = "# Heading\n\nhttps://example.org\n\n```csharp\nvar n = 42;\n```";
        const string withCodeEdit = "# Heading\n\nhttps://example.org\n\n```csharp\nvar n = x1;\n```";
        var editor = CreateEditor();
        var window = new Window { Width = 720, Height = 400, Content = editor };
        try
        {
            window.Show();
            editor.Focus();
            editor.AppendText(original);
            RunHighlight();
            ReplaceToken(editor, "Title", "Heading");
            RunHighlight();
            ReplaceToken(editor, ".com", ".org");
            RunHighlight();
            ReplaceToken(editor, "42", "x1");
            RunHighlight();

            PressControl(window, PhysicalKey.Z);
            Assert.Equal(withLinkEdit, editor.Text);
            RunHighlight();
            PressControl(window, PhysicalKey.Z);
            Assert.Equal(withHeadingEdit, editor.Text);
            RunHighlight();
            PressControl(window, PhysicalKey.Z);
            Assert.Equal(original, editor.Text);
            RunHighlight();
            AssertMarkdownStylesMatchFreshHighlight(editor);

            PressControl(window, PhysicalKey.Y);
            Assert.Equal(withHeadingEdit, editor.Text);
            RunHighlight();
            PressControl(window, PhysicalKey.Y);
            Assert.Equal(withLinkEdit, editor.Text);
            RunHighlight();
            PressControl(window, PhysicalKey.Y);
            Assert.Equal(withCodeEdit, editor.Text);
            RunHighlight();
            AssertMarkdownStylesMatchFreshHighlight(editor);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void UndoReappliesMarkdownStyleWhenTheHighlightPlanIsUnchanged()
    {
        var editor = CreateEditor();
        editor.AppendText("# A");
        ReplaceToken(editor, "A", "B");
        RunHighlight();

        editor.TextEditorCore.UndoRedoProvider.Undo();
        RunHighlight();

        AssertMarkdownStylesMatchFreshHighlight(editor);
    }

    [AvaloniaFact]
    public void ConsecutiveUndoAndRedoBeforeHighlightRestoreStylesForFinalText()
    {
        var editor = CreateEditor();
        editor.AppendText("# A");
        ReplaceToken(editor, "A", "B");
        ReplaceToken(editor, "B", "C");
        RunHighlight();
        var history = editor.TextEditorCore.UndoRedoProvider;

        history.Undo();
        history.Undo();
        RunHighlight();
        Assert.Equal("# A", editor.Text);
        AssertMarkdownStylesMatchFreshHighlight(editor);

        history.Redo();
        history.Redo();
        RunHighlight();
        Assert.Equal("# C", editor.Text);
        AssertMarkdownStylesMatchFreshHighlight(editor);
    }

    [AvaloniaFact]
    public void UndoCrossLineDeleteRestoresMultilineTextWithEmoji()
    {
        const string text = "a\U0001F642\nb\n";
        var editor = CreateEditor();
        editor.AppendText(text);
        editor.EditAndReplace(string.Empty, new Selection(new CaretOffset(1), 3));

        editor.TextEditorCore.UndoRedoProvider.Undo();

        Assert.Equal(text, editor.Text);
    }

    [AvaloniaFact]
    public async Task KeyboardUndoRemovesMultilineClipboardTextAsOneEdit()
    {
        var editor = CreateEditor();
        var window = new Window { Width = 720, Height = 400, Content = editor };
        try
        {
            window.Show();
            editor.Focus();
            editor.AppendText("prefix ");
            var pasted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.TextEditorCore.TextChanged += (_, _) => pasted.TrySetResult();
            await window.Clipboard!.SetTextAsync("line\U0001F642\r\nnext");
            PressControl(window, PhysicalKey.V);
            await pasted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("prefix line\U0001F642\nnext", editor.Text);

            PressControl(window, PhysicalKey.Z);

            Assert.Equal("prefix ", editor.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OpenedFileCannotBeUndoneToAnEmptyDocument()
    {
        var file = await CreateFileAsync("# On disk");
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        await viewModel.OpenFileAsync(file);
        var editor = Assert.IsAssignableFrom<TextEditor>(viewModel.CurrentEditorModel.TextEditor);

        editor.TextEditorCore.UndoRedoProvider.Undo();

        Assert.Equal("# On disk", editor.Text);
        await viewModel.RequestCloseCurrentDocumentAsync();
    }

    [AvaloniaFact]
    public async Task ExternalReloadClearsUndoAndRedo()
    {
        var file = await CreateFileAsync("# On disk");
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        await viewModel.OpenFileAsync(file);
        var model = viewModel.CurrentEditorModel;
        var editor = Assert.IsAssignableFrom<TextEditor>(model.TextEditor);
        var history = editor.TextEditorCore.UndoRedoProvider;
        editor.AppendText(" one");
        editor.AppendText(" two");
        history.Undo();
        await viewModel.SaveDocument();
        viewModel.NewDocument(); // Stop watching the file before changing it on disk.
        const string reloadedText = "# Replaced from disk";
        await File.WriteAllTextAsync(file.FullName, reloadedText);
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.SaveStatusChanged += (_, _) =>
        {
            if (model.SaveStatus == SaveStatus.Saved)
            {
                reloaded.TrySetResult();
            }
        };
        viewModel.CurrentEditorModel = model;
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        history.Undo();
        Assert.Equal(reloadedText, editor.Text);
        history.Redo();
        Assert.Equal(reloadedText, editor.Text);
        await viewModel.RequestCloseCurrentDocumentAsync();
    }

    [AvaloniaFact]
    public async Task SaveDoesNotClearUndoHistory()
    {
        var file = await CreateFileAsync("# On disk");
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        await viewModel.OpenFileAsync(file);
        var editor = Assert.IsAssignableFrom<TextEditor>(viewModel.CurrentEditorModel.TextEditor);
        editor.AppendText(" changed");
        await viewModel.SaveDocument();
        viewModel.NewDocument();

        editor.TextEditorCore.UndoRedoProvider.Undo();

        Assert.Equal("# On disk", editor.Text);
    }

    [AvaloniaFact]
    public void SwitchingTabsKeepsHistoryOnItsOwnEditor()
    {
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        var firstModel = viewModel.CurrentEditorModel;
        var firstEditor = viewModel.EnsureTextEditor(firstModel);
        firstEditor.AppendText("first");
        viewModel.NewDocument();
        var secondEditor = Assert.IsAssignableFrom<TextEditor>(viewModel.CurrentEditorModel.TextEditor);
        secondEditor.AppendText("second");
        viewModel.CurrentEditorModel = firstModel;

        firstEditor.TextEditorCore.UndoRedoProvider.Undo();

        Assert.Equal((string.Empty, "second"), (firstEditor.Text, secondEditor.Text));
    }

    [AvaloniaTheory]
    [InlineData(".cs", "class Example { }", "class", "struct")]
    [InlineData(".json", "{\"value\":42}", "42", "true")]
    public async Task UndoReappliesTheCurrentDocumentHighlightAsync(string extension, string text, string token, string replacement)
    {
        var file = await CreateFileAsync(text, extension);
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        await viewModel.OpenFileAsync(file);
        var editor = Assert.IsAssignableFrom<TextEditor>(viewModel.CurrentEditorModel.TextEditor);
        RunHighlight();
        var expected = editor.GetRunPropertyRange(editor.GetAllDocumentSelection()).ToArray();
        ApplyStyle(editor);
        ReplaceToken(editor, token, replacement);
        RunHighlight();

        editor.TextEditorCore.UndoRedoProvider.Undo();
        RunHighlight();

        Assert.Equal(expected, editor.GetRunPropertyRange(editor.GetAllDocumentSelection()),
            SkiaTextRunPropertyEqualityComparers.IgnoreRenderPropertyComparer);
        viewModel.NewDocument();
    }

    private static TextEditor CreateEditor()
    {
        var viewModel = new SimpleWriteMainViewModel().EditorViewModel;
        return viewModel.EnsureTextEditor(viewModel.CurrentEditorModel);
    }

    private async Task<FileInfo> CreateFileAsync(string text, string extension = ".md")
    {
        var file = new FileInfo(Path.Join(Path.GetTempPath(), $"SimpleWrite-Undo-{Guid.NewGuid():N}{extension}"));
        output.WriteLine(file.FullName);
        await File.WriteAllTextAsync(file.FullName, text);
        return file;
    }

    private static void ApplyStyle(TextEditor editor) =>
        editor.SetRunProperty(property => property with { FontSize = 32 }, editor.GetAllDocumentSelection());

    private static void ReplaceToken(TextEditor editor, string token, string replacement) =>
        editor.EditAndReplace(replacement, new Selection(new CaretOffset(editor.Text.IndexOf(token, StringComparison.Ordinal)), token.Length));

    private static void RunHighlight() => Dispatcher.UIThread.RunJobs(DispatcherPriority.Background);

    private static void PressControl(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.Control);
        window.KeyReleaseQwerty(key, RawInputModifiers.Control);
    }

    private static void AssertMarkdownStylesMatchFreshHighlight(TextEditor editor)
    {
        var expected = CreateEditor();
        expected.AppendText(editor.Text);
        new MarkdownDocumentHighlighter(expected).ApplyHighlight(expected.Text);
        Assert.Equal(expected.GetRunPropertyRange(expected.GetAllDocumentSelection()),
            editor.GetRunPropertyRange(editor.GetAllDocumentSelection()),
            SkiaTextRunPropertyEqualityComparers.IgnoreRenderPropertyComparer);
    }
}
