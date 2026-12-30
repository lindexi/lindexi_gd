using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using XiaoXiIme.Foundation;
using XiaoXiIme.Dictionary;
using XiaoXiIme.ImeCore;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class ProductSettingsWindow : Window
{
    private readonly Func<Task> _refresh;
    private readonly Func<ImeProductSettingsResponse, ImeProductSettings, ProductSettingsWindow, Task<bool>> _save;

    private readonly ComboBox _scheme = new()
    {
        ItemsSource = PhoneticSchemeCatalog.All
            .Select
            (scheme => new ComboBoxItem
                {
                    Name = "Scheme" + scheme.DisplayResourceKey,
                    Content = SchemeNames.Get(scheme.SchemeId),
                    Tag = scheme, IsEnabled = scheme.ProductScheme.HasValue
                }
            ).ToArray(),
        SelectedIndex = 0
    };

    private readonly CheckBox _visible = new()
        { Name = "StatusBarVisible", Content = LocalizedText.Current.Product.Visible, IsChecked = true };

    private readonly TextBlock _current = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _editor = new() { Spacing = 12 };
    private readonly Dictionary<int, CheckBox> _rules = [];
    private readonly Button _apply;
    private readonly Button _ok;
    private ImeProductSettingsResponse? _baseline;
    private ImeStatusBarPosition? _position;
    private bool _updating, _busy, _available, _conflict;

    internal ProductSettingsWindow(ProductUiController owner) : this(owner.RefreshAsync, owner.SaveAsync)
    {
    }

    internal ProductSettingsWindow
    (
        Func<Task> refresh,
        Func<ImeProductSettingsResponse, ImeProductSettings, ProductSettingsWindow, Task<bool>> save
    )
    {
        _refresh = refresh;
        _save = save;
        Title = LocalizedText.Current.Product.SettingsTitle;
        Width = 720;
        Height = 660;
        MinWidth = 620;
        MinHeight = 560;
        var root = new Grid { Margin = new Thickness(20), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(_current);
        _editor.Children.Add(new TextBlock { Text = LocalizedText.Current.Product.SchemeGroup });
        _editor.Children.Add(_scheme);
        _editor.Children.Add(new TextBlock { Text = LocalizedText.Current.Product.Hint, TextWrapping = TextWrapping.Wrap });
        _editor.Children.Add
            (new TextBlock { Text = LocalizedText.Current.Product.UnavailableSchemes, TextWrapping = TextWrapping.Wrap });
        _editor.Children.Add
            (new TextBlock { Text = LocalizedText.Current.Product.FuzzyUnavailable, TextWrapping = TextWrapping.Wrap });
        (ImeFuzzyRule Rule, string Label)[] rules =
        [
            (ImeFuzzyRule.ChC, LocalizedText.Current.Product.FuzzyChC),
            (ImeFuzzyRule.ShS, LocalizedText.Current.Product.FuzzyShS),
            (ImeFuzzyRule.ZhZ, LocalizedText.Current.Product.FuzzyZhZ),
            (ImeFuzzyRule.AngAn, LocalizedText.Current.Product.FuzzyAngAn),
            (ImeFuzzyRule.EngEn, LocalizedText.Current.Product.FuzzyEngEn),
            (ImeFuzzyRule.InIng, LocalizedText.Current.Product.FuzzyInIng),
            (ImeFuzzyRule.IanIang, LocalizedText.Current.Product.FuzzyIanIang),
            (ImeFuzzyRule.UanUang, LocalizedText.Current.Product.FuzzyUanUang),
            (ImeFuzzyRule.AiAn, LocalizedText.Current.Product.FuzzyAiAn),
            (ImeFuzzyRule.UnOng, LocalizedText.Current.Product.FuzzyUnOng)
        ];
        var fuzzy = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto")
        };
        for (var i = 0; i < rules.Length; i++)
        {
            var (rule, label) = rules[i];
            var checkbox = new CheckBox { Name = "Fuzzy" + rule, Content = label, IsChecked = false };
            _rules.Add((int)rule, checkbox);
            checkbox.IsCheckedChanged += (_, _) => UpdateButtons();
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(checkbox, checkbox.Name);
            Grid.SetColumn(checkbox, i % 3);
            Grid.SetRow(checkbox, i / 3);
            fuzzy.Children.Add(checkbox);
        }

        _editor.Children.Add(fuzzy);
        _editor.Children.Add(new TextBlock { Text = LocalizedText.Current.Product.StatusGroup });
        _editor.Children.Add(_visible);
        _editor.Children.Add
        (
            Button
            (
                LocalizedText.Current.Product.Position, () =>
                {
                    _position = null;
                    UpdateButtons();
                }
            )
        );
        _editor.Children.Add(_message);
        var scroll = new ScrollViewer { Content = _editor, Margin = new Thickness(0, 16) };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        var buttons = new WrapPanel();
        buttons.Children.Add
        (
            Button
            (
                LocalizedText.Current.Product.Defaults, () =>
                {
                    if (_busy)
                    {
                        return;
                    }

                    _scheme.SelectedIndex = 0;
                    _visible.IsChecked = true;
                    _position = null;
                    foreach (var rule in _rules.Values)
                    {
                        rule.IsChecked = false;
                    }

                    UpdateButtons();
                }
            )
        );
        buttons.Children.Add
        (
            Button
            (
                LocalizedText.Current.Product.Reload, async () =>
                {
                    if (_busy)
                    {
                        return;
                    }

                    _baseline = null;
                    _conflict = false;
                    await _refresh();
                }
            )
        );
        buttons.Children.Add(Button(LocalizedText.Current.Product.Cancel, () => Close()));
        _apply = Button(LocalizedText.Current.Product.Apply, async () => await SubmitAsync(false));
        _ok = Button(LocalizedText.Current.Product.OK, async () => await SubmitAsync(true));
        buttons.Children.Add(_apply);
        buttons.Children.Add(_ok);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        Content = root;
        _scheme.SelectionChanged += (_, _) => UpdateButtons();
        _visible.IsCheckedChanged += (_, _) => UpdateButtons();
        Closing += (_, e) => e.Cancel = _busy;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_busy)
            {
                Close();
                e.Handled = true;
            }
        };
        UpdateButtons();
    }

    private static Button Button(string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 4) };
        button.Click += (_, _) => action();
        return button;
    }

    private ImeProductSettings Draft => (_baseline?.Settings ?? new()) with
    {
        InputScheme = (_scheme.SelectedItem is ComboBoxItem
        {
            Tag: PhoneticSchemeDefinition { ProductScheme: { } productScheme }
        })
            ? productScheme
            : (_baseline?.Settings.InputScheme ?? ImeProductInputScheme.FullPinyin),
        StatusBarVisible = _visible.IsChecked == true,
        StatusBarPosition = _position,
        FuzzyRuleMask = _rules.Where(p => p.Value.IsChecked == true).Aggregate(0, (mask, p) => mask | (1 << p.Key))
    };

    private bool Dirty => _baseline is not null && Draft != _baseline.Settings;

    internal object ValidationState => new
        { baseline = _baseline?.Settings, draft = Draft, dirty = Dirty, busy = _busy, conflict = _conflict };

    private void ShowCurrentScheme(ImeProductSettingsResponse state)
    {
        _current.Text = LocalizedText.Current.Product.Current.ToString(SchemeNames.Get(state.CurrentInputScheme));
        if (state.InputSchemeSource == "explicitParameter")
        {
            _current.Text += "\n" + LocalizedText.Current.Product.Override.ToString(LocalizedText.Current.Product.ExplicitParameter);
        }
    }

    internal void Observe(ImeProductSettingsResponse state)
    {
        ShowCurrentScheme(state);
        if (_baseline is not null && (_baseline.HostInstanceId != state.HostInstanceId ||
                                      _baseline.Settings.Revision != state.Settings.Revision) && Dirty)
        {
            _conflict = true;
            Message(LocalizedText.Current.Product.Conflict);
        }
        else if (_baseline is null || !Dirty)
        {
            Load(state);
        }

        UpdateButtons();
    }

    private void Load(ImeProductSettingsResponse state)
    {
        _updating = true;
        _baseline = state;
        _scheme.SelectedItem = _scheme.Items.OfType<ComboBoxItem>()
            .Single(item => ((PhoneticSchemeDefinition)item.Tag!).ProductScheme == state.Settings.InputScheme);
        _visible.IsChecked = state.Settings.StatusBarVisible;
        _position = state.Settings.StatusBarPosition;
        foreach (var rule in _rules)
        {
            rule.Value.IsChecked = (state.Settings.FuzzyRuleMask & (1 << rule.Key)) != 0;
        }

        _conflict = false;
        _updating = false;
    }

    internal void Saved(ImeProductSettingsResponse state)
    {
        Load(state);
        ShowCurrentScheme(state);
        Message(LocalizedText.Current.Product.None);
        UpdateButtons();
    }

    internal void Message(string text) => _message.Text = text;

    internal static string GetErrorText(ImeProductSettingsError error) => error switch
    {
        ImeProductSettingsError.None => LocalizedText.Current.Product.None,
        ImeProductSettingsError.Unsupported => LocalizedText.Current.Product.Unsupported,
        ImeProductSettingsError.InvalidSettings => LocalizedText.Current.Product.InvalidSettings,
        ImeProductSettingsError.Conflict => LocalizedText.Current.Product.Conflict,
        ImeProductSettingsError.HostChanged => LocalizedText.Current.Product.HostChanged,
        ImeProductSettingsError.PackageUnavailable => LocalizedText.Current.Product.PackageUnavailable,
        ImeProductSettingsError.StorageUnavailable => LocalizedText.Current.Product.StorageUnavailable,
        _ => LocalizedText.Current.Product.Unsupported
    };

    internal void SetAvailable(bool available)
    {
        _available = available;
        UpdateButtons();
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        _editor.IsEnabled = !busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (_updating)
        {
            return;
        }

        _apply.IsEnabled = !_busy && _available && !_conflict && Dirty &&
                           _baseline?.Error == ImeProductSettingsError.None;
        _ok.IsEnabled = !_busy && _available && !_conflict && _baseline?.Error == ImeProductSettingsError.None;
    }

    private async Task SubmitAsync(bool close)
    {
        if (_baseline is null || _busy)
        {
            return;
        }

        if (!Dirty)
        {
            if (close)
            {
                Close();
            }

            return;
        }

        if (await _save(_baseline, Draft, this) && close)
        {
            Close();
        }
    }
}