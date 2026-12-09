using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace GraphStudio;

internal sealed class PropertyEditor(StackPanel panel, GraphCanvas canvas, Action changed)
{
    private TextBlock? _preview;
    private TextBox? _start;
    private bool _refreshing;

    internal void Refresh()
    {
        _refreshing = true;
        try
        {
            panel.Children.Clear();
            _preview = null;
            _start = null;
            var vertices = canvas.Selection.Where(canvas.Document.Vertices.ContainsKey).ToArray();
            var edges = canvas.Selection.Where(canvas.Document.Edges.ContainsKey).ToArray();
            var texts = canvas.Selection.Where(canvas.Document.Texts.ContainsKey).ToArray();
            if (vertices.Length + edges.Length + texts.Length == 0)
            {
                AddNaming();
                return;
            }

            panel.Children.Add(new TextBlock { Text = texts.Length == 0 ? Strings.Format("Count", vertices.Length, edges.Length) :
                Strings.Format("CountWithText", vertices.Length, edges.Length, texts.Length), Margin = new(0, 0, 0, 6) });
            if (texts.Length > 0)
            {
                var selectedTexts = texts.Select(id => canvas.Document.Texts[id]).ToArray();
                if (vertices.Length + edges.Length == 0)
                {
                    if (selectedTexts is [var single])
                    {
                        var edit = new Button { Content = Strings.Get("EditText"), HorizontalAlignment = HorizontalAlignment.Left };
                        edit.Click += (_, _) => canvas.EditSelectedText(single.Id);
                        panel.Children.Add(edit);
                    }
                    AddColor("TextColor", selectedTexts.Select(t => t.Color).Distinct().ToArray(), color =>
                        UpdateTexts(t => t with { Color = color }));
                }
                AddNumber("FontSize", selectedTexts.Select(t => t.FontSize).Concat(Values(v => v.FontSize, e => e.FontSize)).Distinct().ToArray(),
                    GraphDocument.ValidFont, "InvalidFont", size =>
                    {
                        UpdateTexts(t => t with { FontSize = size }, notify: false);
                        Update(v => v with { FontSize = size }, e => e with { FontSize = size }, forceNotify: true);
                    });
                return;
            }

            if (vertices is [var convert] && edges.Length == 0 && canvas.Document.Vertices[convert].Container is null)
            {
                var button = new Button { Content = Strings.Get("ConvertContainer"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 5) };
                AutomationProperties.SetAutomationId(button, "ConvertContainer");
                button.Click += (_, _) =>
                {
                    Update(v => v with { Container = new Container(240, 160) }, e => e);
                    Refresh();
                };
                panel.Children.Add(button);
            }
            AddField("Label", Values(v => v.Text, e => e.Text), text => text, text => Update(v => v with { Text = text }, e => e with { Text = text }));
            AddNumber("FontSize", Values(v => v.FontSize, e => e.FontSize), GraphDocument.ValidFont, "InvalidFont",
                size => Update(v => v with { FontSize = size }, e => e with { FontSize = size }));

            if (edges.Length == 0)
            {
                AddColor("Fill", Values(v => v.Fill, e => e.Color), color => Update(v => v with { Fill = color }, e => e));
                var borders = vertices.Select(id => canvas.Document.Vertices[id].HasBorder).Distinct().ToArray();
                var border = new CheckBox { Content = Strings.Get("HasBorder"), IsChecked = borders.Length == 1 ? borders[0] : null, Margin = new(0, 5, 0, 3) };
                AutomationProperties.SetAutomationId(border, "HasBorder");
                border.Checked += (_, _) => Update(v => v with { HasBorder = true }, e => e);
                border.Unchecked += (_, _) => Update(v => v with { HasBorder = false }, e => e);
                panel.Children.Add(border);
                AddToggle("DashedBorder", Values(v => v.Dashed, e => e.Dashed), value => Update(v => v with { Dashed = value }, e => e));
                AddColor("Border", Values(v => v.Border, e => e.Color), color => Update(v => v with { Border = color }, e => e));
                AddNumber("BorderWidth", Values(v => v.BorderWidth, e => e.Width), GraphDocument.ValidWidth, "InvalidWidth",
                    width => Update(v => v with { BorderWidth = width }, e => e));
            }
            if (vertices.Length == 0)
            {
                AddToggle("DashedLine", Values(v => v.Dashed, e => e.Dashed), value => Update(v => v, e => e with { Dashed = value }));
                AddColor("LineColor", Values(v => v.Border, e => e.Color), color => Update(v => v, e => e with { Color = color }));
                AddNumber("LineWidth", Values(v => v.BorderWidth, e => e.Width), GraphDocument.ValidWidth, "InvalidWidth",
                    width => Update(v => v, e => e with { Width = width }));
            }

            T[] Values<T>(Func<Vertex, T> vertex, Func<Edge, T> edge) =>
                vertices.Select(id => vertex(canvas.Document.Vertices[id])).Concat(edges.Select(id => edge(canvas.Document.Edges[id]))).Distinct().ToArray();

            void UpdateTexts(Func<CanvasText, CanvasText> transform, bool notify = true)
            {
                bool modified = false;
                foreach (var id in texts) modified |= canvas.Document.Replace(transform(canvas.Document.Texts[id]));
                if (modified && notify) Notify();
            }

            void Notify()
            {
                changed();
                canvas.Refresh();
            }

            void Update(Func<Vertex, Vertex> vertex, Func<Edge, Edge> edge, bool forceNotify = false)
            {
                bool modified = forceNotify;
                foreach (var id in vertices) modified |= canvas.Document.Replace(vertex(canvas.Document.Vertices[id]));
                foreach (var id in edges) modified |= canvas.Document.Replace(edge(canvas.Document.Edges[id]));
                if (modified) Notify();
            }
        }
        finally { _refreshing = false; }
    }

    private void AddToggle(string key, bool[] values, Action<bool> apply)
    {
        var toggle = new CheckBox { Content = Strings.Get(key), IsChecked = values.Length == 1 ? values[0] : null, Margin = new(0, 3, 0, 3) };
        AutomationProperties.SetAutomationId(toggle, key);
        toggle.Checked += (_, _) => apply(true);
        toggle.Unchecked += (_, _) => apply(false);
        panel.Children.Add(toggle);
    }

    private void AddNumber(string key, double[] values, Func<double, bool> valid, string error, Action<double> apply) =>
        AddField(key, values, value => value.ToString("G", CultureInfo.CurrentCulture), text =>
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || !valid(value)) return false;
            apply(value);
            return true;
        }, error);

    private void AddColor(string key, uint[] values, Action<uint> apply) => AddField(key, values,
        value => (value >> 24) == 255 ? $"#{value & 0xFFFFFF:X6}" : $"#{value:X8}", text =>
        {
            text = text.Trim();
            if ((text.Length is not (7 or 9)) || text[0] != '#' ||
                !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)) return false;
            apply(text.Length == 7 ? value | 0xFF000000 : value);
            return true;
        }, "InvalidColor");

    private void AddField<T>(string key, T[] values, Func<T, string> format, Action<string> apply) =>
        AddField(key, values, format, text => { apply(text); return true; }, null);

    private void AddField<T>(string key, T[] values, Func<T, string> format, Func<string, bool> apply, string? errorKey)
    {
        bool mixed = values.Length != 1;
        var input = AddInput(key, mixed ? string.Empty : format(values[0]));
        TextBlock? error = errorKey is null ? null : AddError(errorKey);
        bool edited = false;
        input.ToolTip = mixed ? Strings.Get("Mixed") : null;
        if (mixed)
        {
            AutomationProperties.SetHelpText(input, Strings.Get("Mixed"));
            input.SetValue(System.Windows.Controls.Primitives.TextBoxBase.AcceptsReturnProperty, false);
            input.Tag = Strings.Get("Mixed");
            var placeholder = new TextBlock
            {
                Text = Strings.Get("Mixed"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
                Margin = new(6, 0, 0, 0), Foreground = SystemColors.GrayTextBrush
            };
            var row = (Grid)input.Parent;
            Grid.SetColumn(placeholder, 1);
            row.Children.Add(placeholder);
            input.TextChanged += (_, _) => placeholder.Visibility = input.Text.Length == 0 && mixed ? Visibility.Visible : Visibility.Collapsed;
            input.GotKeyboardFocus += (_, _) => placeholder.Visibility = Visibility.Collapsed;
            input.LostKeyboardFocus += (_, _) => placeholder.Visibility = input.Text.Length == 0 && mixed ? Visibility.Visible : Visibility.Collapsed;
        }
        input.TextChanged += (_, _) => edited = true;
        input.LostKeyboardFocus += (_, _) => Commit();
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (Commit()) canvas.Focus();
            e.Handled = true;
        };

        bool Commit()
        {
            if (_refreshing || !edited) return true;
            bool accepted = apply(input.Text);
            if (error is not null) error.Visibility = accepted ? Visibility.Collapsed : Visibility.Visible;
            if (accepted)
            {
                edited = false;
                mixed = false;
            }
            return accepted;
        }
    }

    private void AddNaming()
    {
        var toggle = new CheckBox { Content = Strings.Get("AutoName"), IsChecked = canvas.Document.Naming.Enabled, Margin = new(0, 0, 0, 7) };
        AutomationProperties.SetAutomationId(toggle, "AutoName");
        panel.Children.Add(toggle);
        var start = _start = AddInput("StartName", canvas.Document.Naming.Start);
        var error = AddError("InvalidName");
        var restart = new Button { Content = Strings.Get("Restart"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 4, 0, 0) };
        AutomationProperties.SetAutomationId(restart, "Restart");
        panel.Children.Add(restart);
        _preview = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
        panel.Children.Add(_preview);
        toggle.Checked += (_, _) => Enable(true);
        toggle.Unchecked += (_, _) => Enable(false);
        restart.Click += (_, _) => Restart();
        start.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Restart(); e.Handled = true; } };
        start.TextChanged += (_, _) =>
        {
            error.Visibility = NameSequence.TryParse(start.Text, out _) ? Visibility.Collapsed : Visibility.Visible;
            UpdatePreview();
        };
        UpdatePreview();

        void Enable(bool enabled)
        {
            canvas.Document.EnableNaming(enabled);
            changed();
            UpdatePreview();
        }

        void Restart()
        {
            var previous = canvas.Document.Naming;
            if (canvas.Document.RestartNaming(start.Text))
            {
                if (previous != canvas.Document.Naming) changed();
                UpdatePreview();
            }
            else error.Visibility = Visibility.Visible;
        }
    }

    internal void UpdatePreview()
    {
        if (_preview is null || _start is null) return;
        var naming = canvas.Document.Naming;
        if (!naming.Enabled || !naming.TryRead(out var sequence, out var index)) { _preview.Text = string.Empty; return; }
        string key = "Preview";
        if (_start.Text != naming.Start && NameSequence.TryParse(_start.Text, out var draft))
        {
            sequence = draft;
            index = 0;
            key = "RestartPreview";
        }
        _preview.Text = Strings.Format(key, sequence.At(index), sequence.At(index + 1), sequence.At(index + 2));
    }

    private TextBox AddInput(string key, string text)
    {
        var row = new Grid { Margin = new(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(78) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        var input = new TextBox { Text = text, MinWidth = 0, VerticalContentAlignment = VerticalAlignment.Center };
        var caption = new Label { Content = Strings.Get(key), Target = input, VerticalAlignment = VerticalAlignment.Center, Padding = new(0, 0, 6, 0) };
        AutomationProperties.SetLabeledBy(input, caption);
        AutomationProperties.SetAutomationId(input, key);
        Grid.SetColumn(input, 1);
        row.Children.Add(caption);
        row.Children.Add(input);
        panel.Children.Add(row);
        return input;
    }

    private TextBlock AddError(string key)
    {
        var error = new TextBlock
        {
            Text = Strings.Get(key), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            Foreground = SystemColors.HotTrackBrush, Margin = new(0, 2, 0, 4)
        };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        panel.Children.Add(error);
        return error;
    }
}
