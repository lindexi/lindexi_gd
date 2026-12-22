using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.ViewModels;

namespace VirtualFileExplorer.Views;

public partial class FileExplorerContentControl : UserControl
{
    private bool _isUpdatingSelection;
    private FileExplorerViewModel? _viewModel;

    public FileExplorerContentControl()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateTemplateSelectors();
        DataContextChanged += OnDataContextChanged;
    }

    public DataTemplate? TileFileTemplate
    {
        get => (DataTemplate?)GetValue(TileFileTemplateProperty);
        set => SetValue(TileFileTemplateProperty, value);
    }

    public static readonly DependencyProperty TileFileTemplateProperty = DependencyProperty.Register(
        nameof(TileFileTemplate), typeof(DataTemplate), typeof(FileExplorerContentControl), new PropertyMetadata(null, OnTemplateChanged));

    public DataTemplate? TileFolderTemplate
    {
        get => (DataTemplate?)GetValue(TileFolderTemplateProperty);
        set => SetValue(TileFolderTemplateProperty, value);
    }

    public static readonly DependencyProperty TileFolderTemplateProperty = DependencyProperty.Register(
        nameof(TileFolderTemplate), typeof(DataTemplate), typeof(FileExplorerContentControl), new PropertyMetadata(null, OnTemplateChanged));

    public DataTemplate? TileFallbackTemplate
    {
        get => (DataTemplate?)GetValue(TileFallbackTemplateProperty);
        set => SetValue(TileFallbackTemplateProperty, value);
    }

    public static readonly DependencyProperty TileFallbackTemplateProperty = DependencyProperty.Register(
        nameof(TileFallbackTemplate), typeof(DataTemplate), typeof(FileExplorerContentControl), new PropertyMetadata(null, OnTemplateChanged));

    public event EventHandler<EntryInvokedEventArgs>? EntryInvoked;

    private static void OnTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (FileExplorerContentControl)d;
        control.UpdateTemplateSelectors();
    }

    private void UpdateTemplateSelectors()
    {
        if (Resources["TileTemplateSelector"] is EntryTemplateSelector selector)
        {
            selector.FileTemplate = TileFileTemplate ?? TileFallbackTemplate ?? (DataTemplate)Resources["DefaultTileFileTemplate"];
            selector.FolderTemplate = TileFolderTemplate ?? TileFallbackTemplate ?? (DataTemplate)Resources["DefaultTileFolderTemplate"];
            selector.DefaultTemplate = TileFallbackTemplate ?? (DataTemplate)Resources["DefaultTileFileTemplate"];
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.SelectionUpdated -= OnViewModelSelectionUpdated;
        }

        _viewModel = e.NewValue as FileExplorerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.SelectionUpdated += OnViewModelSelectionUpdated;
            ApplySelectionFromViewModel();
        }
    }

    private void OnViewModelSelectionUpdated(object? sender, EventArgs e)
    {
        ApplySelectionFromViewModel();
    }

    private void ApplySelectionFromViewModel()
    {
        if (_viewModel is null || _isUpdatingSelection)
        {
            return;
        }

        var selectedPaths = _viewModel.SelectedEntries.Select(entry => entry.Path).ToHashSet();
        _isUpdatingSelection = true;
        try
        {
            SyncSelection(TileListBox, selectedPaths, _viewModel.SelectedEntry?.Path);
            SyncSelection(DetailsListView, selectedPaths, _viewModel.SelectedEntry?.Path);
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private static void SyncSelection(ListBox listBox, HashSet<VirtualPath> selectedPaths, VirtualPath? primaryPath)
    {
        var matchingEntries = listBox.Items.OfType<VirtualFileSystemEntry>()
            .Where(entry => selectedPaths.Contains(entry.Path))
            .ToList();
        var primary = matchingEntries.FirstOrDefault(entry => entry.Path == primaryPath) ?? matchingEntries.FirstOrDefault();

        if (listBox.SelectionMode == SelectionMode.Single)
        {
            listBox.SelectedItem = primary;
            return;
        }

        if (listBox.SelectedItems.OfType<VirtualFileSystemEntry>().ToHashSet().SetEquals(matchingEntries) && listBox.SelectedItem == primary)
        {
            return;
        }

        listBox.SelectedItems.Clear();
        if (primary is not null)
        {
            listBox.SelectedItems.Add(primary);
        }
        foreach (var entry in matchingEntries.Where(entry => entry != primary))
        {
            listBox.SelectedItems.Add(entry);
        }
    }

    private static IReadOnlyList<VirtualFileSystemEntry> GetSelectedEntries(Selector selector)
    {
        return selector switch
        {
            ListView listView when listView.SelectionMode == SelectionMode.Single => GetSingleSelectedEntry(listView.SelectedItem),
            ListView listView => listView.SelectedItems.OfType<VirtualFileSystemEntry>().ToList(),
            ListBox listBox when listBox.SelectionMode == SelectionMode.Single => GetSingleSelectedEntry(listBox.SelectedItem),
            ListBox listBox => listBox.SelectedItems.OfType<VirtualFileSystemEntry>().ToList(),
            _ => Array.Empty<VirtualFileSystemEntry>()
        };
    }

    private static IReadOnlyList<VirtualFileSystemEntry> GetSingleSelectedEntry(object? selectedItem)
    {
        return selectedItem is VirtualFileSystemEntry entry
            ? new[] { entry }
            : Array.Empty<VirtualFileSystemEntry>();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null || _isUpdatingSelection || _viewModel.IsUpdatingEntries || e.OriginalSource != sender)
        {
            return;
        }

        var selector = (Selector)sender;
        var selectedEntries = GetSelectedEntries(selector);

        _viewModel.UpdateSelection(selectedEntries, selector.SelectedItem as VirtualFileSystemEntry);
    }

    private void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as Selector)?.SelectedItem is VirtualFileSystemEntry entry)
        {
            EntryInvoked?.Invoke(this, new EntryInvokedEventArgs(entry));
        }
    }

    private void OnListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if ((sender as Selector)?.SelectedItem is VirtualFileSystemEntry entry)
        {
            EntryInvoked?.Invoke(this, new EntryInvokedEventArgs(entry));
            e.Handled = true;
        }
    }
}
