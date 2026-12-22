using System.Windows;
using System.Windows.Controls;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.ViewModels;

namespace VirtualFileExplorer.Views;

public partial class FolderPickerWindow : Window
{
    private readonly FileExplorerViewModel _viewModel = new();
    private VirtualFolderInfo? _selectedFolder;

    public FolderPickerWindow(VirtualFileManager fileManager, VirtualFolderInfo initialFolder, string title)
        : this(fileManager, fileManager?.RootFolder.Path ?? VirtualPath.Root, initialFolder, title)
    {
    }

    private FolderPickerWindow(VirtualFileManager fileManager, VirtualPath browseRoot, VirtualFolderInfo initialFolder, string title)
    {
        ArgumentNullException.ThrowIfNull(fileManager);
        ArgumentNullException.ThrowIfNull(initialFolder);
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("标题不能为空。", nameof(title));
        }

        InitializeComponent();
        Title = title;
        _viewModel.RunUiActionAsync = action => ExplorerUiAction.RunAsync(this, action);
        _viewModel.DisplayMode = FileExplorerDisplayMode.Details;
        _viewModel.SelectionMode = SelectionMode.Single;
        _viewModel.EntryFilter = FileExplorerEntryFilter.FoldersOnly;
        DataContext = _viewModel;
        PickerContentControl.EntryInvoked += OnEntryInvoked;

        Closed += (_, _) => _viewModel.CancelPendingOperations();
        Loaded += async (_, _) => await _viewModel.RunUiActionAsync(() =>
            _viewModel.InitializeBrowseRootAsync(fileManager, browseRoot, initialFolder.Path));
    }

    public static VirtualFolderInfo? PickFolder(Window? owner, VirtualFileManager fileManager, VirtualFolderInfo initialFolder, string title)
    {
        return PickFolder(owner, fileManager, fileManager?.RootFolder.Path ?? VirtualPath.Root, initialFolder, title);
    }

    internal static VirtualFolderInfo? PickFolder(Window? owner, VirtualFileManager fileManager, VirtualPath browseRoot, VirtualFolderInfo initialFolder, string title)
    {
        var window = new FolderPickerWindow(fileManager, browseRoot, initialFolder, title)
        {
            Owner = owner
        };

        return window.ShowDialog() == true ? window._selectedFolder : null;
    }

    private async void OnEntryInvoked(object? sender, EntryInvokedEventArgs e)
    {
        await _viewModel.RunUiActionAsync(() => _viewModel.OpenEntryAsync(e.Entry));
    }

    private void OnUseCurrentFolderClick(object sender, RoutedEventArgs e)
    {
        ConfirmFolder(_viewModel.CurrentFolder);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        ConfirmFolder(_viewModel.SelectedEntry as VirtualFolderInfo ?? _viewModel.CurrentFolder);
    }

    private void ConfirmFolder(VirtualFolderInfo? folder)
    {
        if (!_viewModel.IsBusy && folder is not null)
        {
            _selectedFolder = folder;
            DialogResult = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
