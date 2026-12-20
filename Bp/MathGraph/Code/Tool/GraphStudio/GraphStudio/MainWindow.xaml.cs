using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;

namespace GraphStudio;

public partial class MainWindow : Window
{
    private const string Extension = ".graphstudio";
    private readonly DocumentSession _session = new();
    private readonly GraphCanvas _canvas = new();
    private readonly PropertyEditor _editor;

    /// <summary>创建画布、绘图工具和文档操作。</summary>
    public MainWindow()
    {
        InitializeComponent();
        CanvasHost.Child = _canvas;
        _editor = new(PropertiesPanel, _canvas, MarkChanged);
        _canvas.SelectionChanged += _editor.Refresh;
        _canvas.DocumentChanged += () => { MarkChanged(); _editor.UpdatePreview(); };

        AddFileAction("New", "Ctrl+N", NewDocument);
        AddFileAction("Open", "Ctrl+O", OpenDocument);
        AddFileAction("Save", "Ctrl+S", () => SaveDocument());
        AddFileAction("SaveAs", "Ctrl+Shift+S", () => SaveDocument(saveAs: true));
        AddTool(GraphTool.Select, "Select", true);
        AddTool(GraphTool.Vertex, "Vertex");
        AddTool(GraphTool.Directed, "Directed");
        AddTool(GraphTool.Undirected, "Undirected");
        LoadDocument();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) || SystemParameters.HighContrast) return;
        // DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_MAINWINDOW (Mica).
        int backdrop = 2;
        var source = (HwndSource)PresentationSource.FromVisual(this);
        if (DwmSetWindowAttribute(source.Handle, 38, ref backdrop, sizeof(int)) == 0 &&
            DwmExtendFrameIntoClientArea(source.Handle, new FrameMargins(-1, -1, -1, -1)) == 0)
        {
            Background = System.Windows.Media.Brushes.Transparent;
            if (source.CompositionTarget is { } target) target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        }
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, in FrameMargins margins);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FrameMargins(int left, int right, int top, int bottom)
    {
        private readonly int _left = left;
        private readonly int _right = right;
        private readonly int _top = top;
        private readonly int _bottom = bottom;
    }

    private void AddFileAction(string key, string shortcut, Action action)
    {
        string label = Strings.Get(key);
        var button = new Button { Content = label, ToolTip = $"{label} ({shortcut})", MinWidth = 54, Margin = new(0, 0, 4, 0), Padding = new(7, 2, 7, 2) };
        AutomationProperties.SetAutomationId(button, key);
        button.Click += (_, _) => action();
        FileActions.Children.Add(button);
    }

    private void AddTool(GraphTool tool, string key, bool selected = false)
    {
        var button = new RadioButton { Content = Strings.Get(key), GroupName = nameof(Tools), IsChecked = selected, Margin = new(0, 3, 0, 3) };
        AutomationProperties.SetAutomationId(button, key);
        button.Checked += (_, _) => { _canvas.Tool = tool; _canvas.Focus(); };
        Tools.Children.Add(button);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        HandleDragAlt(e);
        if (e.Handled) return;
        if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Escape) e.Handled = _canvas.CancelGesture();
        else if (Keyboard.Modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            switch (e.Key)
            {
                case Key.N when !shift: NewDocument(); break;
                case Key.O when !shift: OpenDocument(); break;
                case Key.S: SaveDocument(shift); break;
                default: return;
            }
            e.Handled = true;
        }
        if (!e.Handled) base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        HandleDragAlt(e);
        if (!e.Handled) base.OnPreviewKeyUp(e);
    }

    private void HandleDragAlt(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt && _canvas.UpdateMoveForAlt())
            e.Handled = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = !ConfirmDiscard();
        base.OnClosing(e);
    }

    private void MarkChanged()
    {
        if (_session.IsDirty) return;
        _session.IsDirty = true;
        UpdateTitle();
    }

    private string DocumentName => _session.Path is string path ? System.IO.Path.GetFileName(path) : Strings.Get("Untitled");
    private void UpdateTitle() => Title = $"{DocumentName}{(_session.IsDirty ? " *" : "")} — {Strings.Get("AppTitle")}";

    private void LoadDocument()
    {
        _canvas.Load(_session.Document);
        UpdateTitle();
    }

    private bool ConfirmDiscard()
    {
        _canvas.Focus();
        _canvas.CancelGesture();
        if (!_session.IsDirty) return true;

        var dialog = new Window
        {
            Owner = this, Title = Strings.Get("SavePrompt"), SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var content = new StackPanel { Margin = new(18), MinWidth = 300, MaxWidth = 520 };
        content.Children.Add(new TextBlock { Text = Strings.Format("Unsaved", DocumentName), TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        var save = new Button { Content = Strings.Get("Save"), IsDefault = true, MinWidth = 72, Margin = new(0, 0, 6, 0) };
        var discard = new Button { Content = Strings.Get("Discard"), MinWidth = 72, Margin = new(0, 0, 6, 0) };
        var cancel = new Button { Content = Strings.Get("Cancel"), IsCancel = true, MinWidth = 72 };
        bool shouldSave = false;
        save.Click += (_, _) => { shouldSave = true; dialog.DialogResult = true; };
        discard.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(save);
        actions.Children.Add(discard);
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog() == true && (!shouldSave || SaveDocument());
    }

    private void NewDocument()
    {
        if (!ConfirmDiscard()) return;
        _session.New();
        LoadDocument();
    }

    private void OpenDocument()
    {
        var picker = new OpenFileDialog { Filter = Strings.Get("FileFilter"), DefaultExt = Extension };
        try
        {
            if (picker.ShowDialog(this) != true || !ConfirmDiscard()) return;
            _session.Open(picker.FileName);
        }
        catch (Exception error) when (DocumentSession.IsFileError(error) || error is COMException)
        {
            ShowFileError("OpenFailed", picker.FileName, error);
            return;
        }
        LoadDocument();
    }

    private bool SaveDocument(bool saveAs = false)
    {
        _canvas.Focus();
        _canvas.CancelGesture();
        var path = _session.Path;
        try
        {
            if (saveAs || path is null)
            {
                var picker = new SaveFileDialog { Filter = Strings.Get("FileFilter"), DefaultExt = Extension, FileName = DocumentName };
                if (picker.ShowDialog(this) != true) return false;
                path = picker.FileName;
            }
            _session.Save(path);
        }
        catch (Exception error) when (DocumentSession.IsFileError(error) || error is COMException)
        {
            ShowFileError("SaveFailed", path, error);
            return false;
        }
        UpdateTitle();
        return true;
    }

    private void ShowFileError(string key, string? path, Exception error) => MessageBox.Show(this,
        Strings.Format(key, string.IsNullOrEmpty(path) ? DocumentName : path, error.Message), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
}
