using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Skia;

using LightTextEditorPlus;
using LightTextEditorPlus.Configurations;
using LightTextEditorPlus.Core.Document.UndoRedo;
using LightTextEditorPlus.Document;
using LightTextEditorPlus.Editing;
using LightTextEditorPlus.Highlighters;
using LightTextEditorPlus.Primitive;
using LightTextEditorPlus.Core.Primitive;

using SimpleWrite.Business.ShortcutManagers;
using SimpleWrite.Business.Snippets;

using SkiaSharp;

using System;
using System.IO;
using Avalonia.Threading;
using LightTextEditorPlus.Platform;
using SimpleWrite.Business.TextEditors.CommandPatterns;

namespace SimpleWrite.Business.TextEditors;

/// <summary>
/// 文本编辑器
/// </summary>
internal sealed class SimpleWriteTextEditor : TextEditor
{
    public SimpleWriteTextEditor()
    {
        _dispatcherRequiring =
            new AvaloniaTextEditorDispatcherRequiring(ApplyHighlight, Dispatcher.UIThread,
                DispatcherPriority.Background);
        _undoRedoProvider = new SimpleWriteUndoRedoProvider(this);

        CaretConfiguration.SelectionBrush = new Color(0x9F, 0x26, 0x3F, 0xC7);
        CaretConfiguration.ShowCaretAndSelectionInReadonlyMode = true;

        this.UseWpfLineSpacingStyle();

        TextEditorCore.TextChanged += TextEditorCore_TextChanged;

        SizeToContent = SizeToContent.Height;

        var normalFontSize = 20;

        SetStyleTextRunProperty(runProperty => runProperty with
        {
            FontSize = normalFontSize,
            Foreground = new SolidColorSkiaTextBrush(SKColors.Azure)
        });

        SetDocumentHighlightDefinition(DocumentHighlightDefinition.Markdown);

    }

    private readonly AvaloniaTextEditorDispatcherRequiring _dispatcherRequiring;
    private readonly SimpleWriteUndoRedoProvider _undoRedoProvider;
    private bool _rebuildMarkdownHighlighter;

    protected override ITextEditorUndoRedoProvider BuildCustomTextEditorUndoRedoProvider() => _undoRedoProvider;

    internal void ResetUndoRedoHistory()
    {
        _undoRedoProvider.Clear();
        RefreshMarkdownHighlight();
    }

    internal void RefreshMarkdownHighlight()
    {
        if (DocumentHighlightDefinition.Category == DocumentHighlightCategory.Markdown)
        {
            _rebuildMarkdownHighlighter = true;
            _dispatcherRequiring.Require();
        }
    }

    public CommandPatternManager? CommandPatternManager { get; init; }

    public void SetDocumentHighlightDefinition(DocumentHighlightDefinition definition)
    {
        _documentHighlightDefinition = definition;
        DocumentHighlighter = CreateDocumentHighlighter(definition);
        _rebuildMarkdownHighlighter = false;
        _dispatcherRequiring.Require();
    }

    /// <summary>
    /// 当前文档的高亮定义。
    /// </summary>
    internal DocumentHighlightDefinition DocumentHighlightDefinition => _documentHighlightDefinition;

    private DocumentHighlightDefinition _documentHighlightDefinition = DocumentHighlightDefinition.Markdown;

    private void TextEditorCore_TextChanged(object? sender, EventArgs e)
    {
        _dispatcherRequiring.Require();
    }

    private void ApplyHighlight()
    {
        if (_rebuildMarkdownHighlighter)
        {
            // Replayed runs can carry old styles even when the cached highlight plan is unchanged.
            DocumentHighlighter = CreateDocumentHighlighter(DocumentHighlightDefinition);
            _rebuildMarkdownHighlighter = false;
        }

        if (DocumentHighlighter is {} documentHighlighter)
        {
            documentHighlighter.ApplyHighlight(Text);
            InvalidateVisual();
        }
    }

    /// <summary>
    /// 快捷键执行器
    /// </summary>
    public required ShortcutExecutor ShortcutExecutor { get; init; }

    /// <summary>
    /// 代码片管理器
    /// </summary>
    public required SnippetManager SnippetManager { get; init; }

    public IDocumentHighlighter? DocumentHighlighter { get; private set; }

    /// <summary>
    /// 当前文档的文件路径。用于图片粘贴策略推导图片保存目录。
    /// 由 <see cref="ViewModels.EditorViewModel"/> 在创建编辑器和另存为时设置。
    /// </summary>
    internal FileInfo? DocumentFilePath { get; set; }

    /// <summary>
    /// 获取或设置是否启用回车自动缩进。默认为 <see langword="true"/>。
    /// </summary>
    public bool IsAutoIndentEnabled { get; set; } = true;

    private IDocumentHighlighter CreateDocumentHighlighter(DocumentHighlightDefinition definition)
    {
        return definition.Category switch
        {
            DocumentHighlightCategory.Markdown => new MarkdownDocumentHighlighter(this),
            DocumentHighlightCategory.CSharp => new CSharpDocumentHighlighter(this),
            DocumentHighlightCategory.Other => new OtherCodeDocumentHighlighter(this,
                definition.LanguageId ?? throw new InvalidOperationException("Other highlighter requires language id.")),
            _ => throw new ArgumentOutOfRangeException(nameof(definition))
        };
    }

    protected override TextEditorHandler CreateTextEditorHandler()
    {
        return new SimpleWriteTextEditorHandler(this);
    }

    protected override void Render(in AvaloniaTextEditorDrawingContext context)
    {
        if (DocumentHighlighter is {} documentHighlighter)
        {
            documentHighlighter.RenderBackground(in context);

            base.Render(in context);

            documentHighlighter.RenderForeground(in context);
        }
        else
        {
            base.Render(in context);
        }
    }

    private ScrollViewer? _scrollViewer;

    /// <summary>
    /// 设置所属的 ScrollViewer，用于获取可见范围。
    /// 由业务端（如 MainEditorView）在将 TextEditor 放入布局后显式调用。
    /// </summary>
    /// <param name="scrollViewer"></param>
    public void SetScrollViewer(ScrollViewer? scrollViewer)
    {
        _scrollViewer = scrollViewer;
    }

    protected override TextRect? GetViewport()
    {
        if (_scrollViewer is not { } scrollViewer)
        {
            return null;
        }

        double offsetX = scrollViewer.Offset.X;
        double offsetY = scrollViewer.Offset.Y;
        double viewportWidth = scrollViewer.Viewport.Width;
        double viewportHeight = scrollViewer.Viewport.Height;
        return new TextRect(offsetX, offsetY, viewportWidth, viewportHeight);
    }
}