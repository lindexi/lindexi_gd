using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using FourierContour;

namespace FourierLab;

public partial class LabWindow
{
    private static readonly Brush BackgroundBrush = TrajectoryView.MakeBrush("#0A1424");
    private static readonly Brush PanelBrush = TrajectoryView.MakeBrush("#142239");
    private static readonly Brush BorderBrushColor = TrajectoryView.MakeBrush("#2C415F");
    private static readonly Brush TextBrush = TrajectoryView.MakeBrush("#EDF5FF");
    private static readonly Brush MutedBrush = TrajectoryView.MakeBrush("#B3C6DF");
    private static readonly Brush AccentBrush = TrajectoryView.MakeBrush("#5EEAD4");
    private static readonly Brush NoticeBrush = TrajectoryView.MakeBrush("#FCD888");
    private readonly TrajectoryView _trajectory = new() { ClipToBounds = true };
    private readonly ComboBox _order = new();
    private readonly CheckBox _orderEnabled = new();
    private readonly TextBox[] _fields = [new(), new(), new(), new(), new(), new()];
    private readonly Button _play = CreateButton("Play", primary: true);
    private readonly Button _step = CreateButton("Step");
    private readonly Button _reset = CreateButton("Reset");
    private readonly Button _example = CreateButton("Example");
    private readonly Button _load = CreateButton("Load");
    private readonly Button _apply = CreateButton("Apply", primary: true);
    private readonly TextBlock _source = CreateText(string.Empty, 12, MutedBrush);
    private readonly TextBlock _importMessage = CreateText(string.Empty, 12, NoticeBrush);
    private readonly TextBlock _editorMessage = CreateText(string.Empty, 12, NoticeBrush);
    private readonly TextBlock _stepValue = CreateText(string.Empty, 13, TextBrush);
    private readonly TextBlock _positionValue = CreateText(string.Empty, 13, TextBrush);
    private readonly TextBlock _playbackState = CreateText(string.Empty, 12, AccentBrush);

    private void InitializeLayout(string title, string description, FrameworkElement decomposition)
    {
        Title = title;
        Width = 1150;
        Height = 760;
        MinWidth = 940;
        MinHeight = 610;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = BackgroundBrush;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        NameScope.SetNameScope(this, new NameScope());

        Identify(_play, "PlayButton");
        Identify(_step, "StepButton");
        Identify(_reset, "ResetButton");
        Identify(_example, "ExampleButton");
        Identify(_load, "LoadButton");
        Identify(_apply, "ApplyButton");
        Identify(_order, "OrderSelector");
        Identify(_orderEnabled, "OrderEnabledCheckBox");
        Identify(_stepValue, "StepValue");
        Identify(_positionValue, "PreviewPosition");
        Identify(_playbackState, "PlaybackState");
        Identify(_importMessage, "ImportStatus");
        Identify(_editorMessage, "EditorStatus");

        var root = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var sources = new StackPanel { Width = 300, Margin = new Thickness(12, 0, 0, 0) };
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal };
        fileButtons.Children.Add(_example);
        fileButtons.Children.Add(_load);
        sources.Children.Add(fileButtons);
        _source.Margin = new Thickness(0, 5, 0, 0);
        sources.Children.Add(_source);
        sources.Children.Add(_importMessage);
        DockPanel.SetDock(sources, Dock.Right);
        header.Children.Add(sources);

        var heading = new StackPanel();
        heading.Children.Add(CreateText(LabText.Get("Eyebrow"), 12, AccentBrush, FontWeights.SemiBold));
        heading.Children.Add(CreateText(title, 27, TextBrush, FontWeights.SemiBold));
        var descriptionText = CreateText(description, 13, MutedBrush);
        descriptionText.TextWrapping = TextWrapping.Wrap;
        descriptionText.MaxHeight = 38;
        descriptionText.ToolTip = description;
        heading.Children.Add(descriptionText);
        header.Children.Add(heading);
        root.Children.Add(header);

        var plots = new Grid();
        plots.ColumnDefinitions.Add(new ColumnDefinition());
        plots.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        plots.ColumnDefinitions.Add(new ColumnDefinition());
        plots.Children.Add(CreatePlot("Decomposition", "DecompositionHint", decomposition));
        var right = CreatePlot("Trajectory", "TrajectoryHint", _trajectory);
        Grid.SetColumn(right, 2);
        plots.Children.Add(right);
        Grid.SetRow(plots, 1);
        root.Children.Add(plots);

        var controls = new Grid();
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new DockPanel { LastChildFill = false };
        toolbar.Children.Add(_play);
        toolbar.Children.Add(_step);
        toolbar.Children.Add(_reset);
        foreach (TextBlock readout in new[] { _playbackState, _stepValue, _positionValue })
        {
            readout.VerticalAlignment = VerticalAlignment.Center;
            readout.Margin = new Thickness(10, 0, 0, 0);
            readout.FontFamily = new FontFamily("Segoe UI");
            toolbar.Children.Add(readout);
        }
        controls.Children.Add(toolbar);

        var editor = BuildEditor();
        Grid.SetRow(editor, 1);
        controls.Children.Add(editor);
        var controlPanel = CreatePanel(controls);
        controlPanel.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(controlPanel, 2);
        root.Children.Add(controlPanel);
    }

    private FrameworkElement BuildEditor()
    {
        var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        var selector = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(75) });
        selector.Children.Add(CreateText(LabText.Get("Order"), 12, MutedBrush));
        for (int k = 1; k <= ContourData.Order; k++)
        {
            _order.Items.Add(k);
        }
        _order.MinHeight = 28;
        AutomationProperties.SetName(_order, LabText.Get("Order"));
        selector.Children.Add(_order);
        row.Children.Add(selector);

        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _orderEnabled.Content = LabText.Get("Enabled");
        _orderEnabled.Foreground = TextBrush;
        _orderEnabled.VerticalAlignment = VerticalAlignment.Bottom;
        _orderEnabled.Margin = new Thickness(2, 0, 14, 6);
        Grid.SetColumn(_orderEnabled, 1);
        row.Children.Add(_orderEnabled);

        string[] names = ["OffsetX", "OffsetY", "CoefficientA", "CoefficientB", "CoefficientC", "CoefficientD"];
        for (int i = 0; i < _fields.Length; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var item = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            string label = LabText.Get(names[i]);
            item.Children.Add(CreateText(label, 12, MutedBrush));
            TextBox field = _fields[i];
            field.MinWidth = 0;
            field.MinHeight = 28;
            field.Padding = new Thickness(5, 2, 5, 2);
            field.MaxLength = 64;
            field.VerticalContentAlignment = VerticalAlignment.Center;
            Identify(field, names[i]);
            AutomationProperties.SetName(field, label);
            item.Children.Add(field);
            Grid.SetColumn(item, i + 2);
            row.Children.Add(item);
        }

        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _apply.VerticalAlignment = VerticalAlignment.Bottom;
        _apply.Margin = new Thickness(0);
        Grid.SetColumn(_apply, _fields.Length + 2);
        row.Children.Add(_apply);

        var editor = new StackPanel();
        editor.Children.Add(row);
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 5, 0, 0) };
        footer.Children.Add(CreateText(LabText.Get("EditorHint"), 12, MutedBrush));
        _editorMessage.Margin = new Thickness(14, 0, 0, 0);
        footer.Children.Add(_editorMessage);
        editor.Children.Add(footer);
        return editor;
    }

    private static Border CreatePlot(string title, string hint, FrameworkElement plot)
    {
        var content = new DockPanel();
        var caption = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        caption.Children.Add(CreateText(LabText.Get(title), 16, TextBrush, FontWeights.SemiBold));
        caption.Children.Add(CreateText(LabText.Get(hint), 12, MutedBrush));
        DockPanel.SetDock(caption, Dock.Top);
        content.Children.Add(caption);
        content.Children.Add(new Border { Child = plot, ClipToBounds = true });
        return CreatePanel(content);
    }

    private static Border CreatePanel(UIElement child) => new()
    {
        Background = PanelBrush,
        BorderBrush = BorderBrushColor,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12),
        Child = child
    };

    private static TextBlock CreateText(string value, double size, Brush foreground, FontWeight? weight = null) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = foreground,
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Button CreateButton(string text, bool primary = false) => new()
    {
        Content = LabText.Get(text),
        Background = primary ? AccentBrush : TextBrush,
        Foreground = BackgroundBrush,
        BorderBrush = BorderBrushColor,
        Padding = new Thickness(13, 4, 13, 4),
        MinHeight = 30,
        MinWidth = 60,
        Margin = new Thickness(0, 0, 6, 0)
    };

    private void Identify(FrameworkElement element, string name)
    {
        element.Name = name;
        RegisterName(name, element);
        AutomationProperties.SetAutomationId(element, name);
    }
}
