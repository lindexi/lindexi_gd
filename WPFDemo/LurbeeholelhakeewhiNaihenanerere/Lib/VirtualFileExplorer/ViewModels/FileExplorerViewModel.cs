using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using VirtualFileExplorer.Views;
using System.Windows.Controls;
using System.Windows.Input;
using VirtualFileExplorer.Core;

namespace VirtualFileExplorer.ViewModels;

public sealed class FileExplorerViewModel : NotifyObject
{
    private readonly AsyncRelayCommand _refreshCommand;
    private readonly AsyncRelayCommand _navigateUpCommand;
    private readonly AsyncRelayCommand _openEntryCommand;
    private readonly AsyncRelayCommand _navigateBreadcrumbCommand;
    private readonly RelayCommand _switchToTileViewCommand;
    private readonly RelayCommand _switchToDetailsViewCommand;
    private readonly List<VirtualFileSystemEntry> _sourceEntries = new();
    private VirtualFileManager? _fileManager;
    private CancellationTokenSource _managerLifetime = new();
    private VirtualFolderInfo? _browseRoot;
    private VirtualPath _startPath = VirtualPath.Root;
    private VirtualPath _relativePath;
    private VirtualFolderInfo? _currentFolder;
    private VirtualFileSystemEntry? _selectedEntry;
    private FileExplorerDisplayMode _displayMode = FileExplorerDisplayMode.Tile;
    private string _statusText = "未设置文件管理器";
    private string _searchText = string.Empty;
    private FileExplorerEntryFilter _entryFilter = FileExplorerEntryFilter.All;
    private FileExplorerSortField _sortField = FileExplorerSortField.Name;
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;
    private SelectionMode _selectionMode = SelectionMode.Extended;
    private bool _isBusy;

    public FileExplorerViewModel()
    {
        _refreshCommand = new AsyncRelayCommand(_ => RunUiActionAsync(() => RefreshAsync()), _ => FileManager is not null && !IsBusy);
        _navigateUpCommand = new AsyncRelayCommand(_ => RunUiActionAsync(() => NavigateUpAsync()), _ => !_relativePath.IsRoot && !IsBusy);
        _openEntryCommand = new AsyncRelayCommand(parameter => RunUiActionAsync(() => OpenEntryInternalAsync(parameter)), parameter => !IsBusy && (parameter ?? SelectedEntry) is VirtualFolderInfo);
        _navigateBreadcrumbCommand = new AsyncRelayCommand(parameter => RunUiActionAsync(() => NavigateBreadcrumbAsync(parameter)), parameter => parameter is RelativeFolderLink { IsCurrent: false } && !IsBusy);
        _switchToTileViewCommand = new RelayCommand(_ => DisplayMode = FileExplorerDisplayMode.Tile, _ => DisplayMode != FileExplorerDisplayMode.Tile);
        _switchToDetailsViewCommand = new RelayCommand(_ => DisplayMode = FileExplorerDisplayMode.Details, _ => DisplayMode != FileExplorerDisplayMode.Details);

        FilterOptions = new ReadOnlyCollection<ExplorerOption<FileExplorerEntryFilter>>(
            new[]
            {
                new ExplorerOption<FileExplorerEntryFilter>(FileExplorerEntryFilter.All, "全部"),
                new ExplorerOption<FileExplorerEntryFilter>(FileExplorerEntryFilter.FoldersOnly, "仅文件夹"),
                new ExplorerOption<FileExplorerEntryFilter>(FileExplorerEntryFilter.FilesOnly, "仅文件"),
            });

        SortOptions = new ReadOnlyCollection<ExplorerOption<FileExplorerSortField>>(
            new[]
            {
                new ExplorerOption<FileExplorerSortField>(FileExplorerSortField.Name, "按名称"),
                new ExplorerOption<FileExplorerSortField>(FileExplorerSortField.Type, "按类型"),
                new ExplorerOption<FileExplorerSortField>(FileExplorerSortField.Size, "按大小"),
                new ExplorerOption<FileExplorerSortField>(FileExplorerSortField.ModifiedTime, "按修改时间"),
                new ExplorerOption<FileExplorerSortField>(FileExplorerSortField.CreatedTime, "按创建时间"),
            });
    }

    public ObservableCollection<VirtualFileSystemEntry> Entries { get; } = new();

    public ObservableCollection<VirtualFileSystemEntry> SelectedEntries { get; } = new();

    public ObservableCollection<RelativeFolderLink> Breadcrumbs { get; } = new();

    internal bool IsUpdatingEntries { get; private set; }

    internal event EventHandler? SelectionUpdated;

    internal Func<Func<Task>, Task> RunUiActionAsync { get; set; } = action => ExplorerUiAction.RunAsync(null, action);

    public IReadOnlyList<ExplorerOption<FileExplorerEntryFilter>> FilterOptions { get; }

    public IReadOnlyList<ExplorerOption<FileExplorerSortField>> SortOptions { get; }

    public ICommand RefreshCommand => _refreshCommand;

    public ICommand NavigateUpCommand => _navigateUpCommand;

    public ICommand OpenEntryCommand => _openEntryCommand;

    public ICommand NavigateBreadcrumbCommand => _navigateBreadcrumbCommand;

    public ICommand SwitchToTileViewCommand => _switchToTileViewCommand;

    public ICommand SwitchToDetailsViewCommand => _switchToDetailsViewCommand;

    public VirtualFileManager? FileManager
    {
        get => _fileManager;
        private set => SetField(ref _fileManager, value);
    }

    public VirtualFolderInfo? CurrentFolder
    {
        get => _currentFolder;
        private set
        {
            if (SetField(ref _currentFolder, value))
            {
                OnPropertyChanged(nameof(CurrentFolderPath));
                RefreshCommandStates();
            }
        }
    }

    public string CurrentFolderPath => CurrentFolder?.Path.ToString() ?? string.Empty;

    public VirtualFileSystemEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (SetField(ref _selectedEntry, value))
            {
                OnPropertyChanged(nameof(CanRenameSelected));
                OnPropertyChanged(nameof(CanCopySelected));
                OnPropertyChanged(nameof(CanMoveSelected));
                OnPropertyChanged(nameof(CanDeleteSelected));
                RefreshCommandStates();
            }
        }
    }

    public FileExplorerDisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (SetField(ref _displayMode, value))
            {
                OnPropertyChanged(nameof(IsTileView));
                OnPropertyChanged(nameof(IsDetailsView));
                RefreshCommandStates();
            }
        }
    }

    public SelectionMode SelectionMode
    {
        get => _selectionMode;
        set
        {
            if (SetField(ref _selectionMode, value))
            {
                OnPropertyChanged(nameof(IsMultiSelectionEnabled));
            }
        }
    }

    public bool IsMultiSelectionEnabled => SelectionMode != SelectionMode.Single;

    public bool IsTileView => DisplayMode == FileExplorerDisplayMode.Tile;

    public bool IsDetailsView => DisplayMode == FileExplorerDisplayMode.Details;

    public bool HasEntries => Entries.Count > 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                RefreshCommandStates();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetField(ref _searchText, value))
            {
                ApplyEntriesView();
            }
        }
    }

    public FileExplorerEntryFilter EntryFilter
    {
        get => _entryFilter;
        set
        {
            if (SetField(ref _entryFilter, value))
            {
                ApplyEntriesView();
            }
        }
    }

    public FileExplorerSortField SortField
    {
        get => _sortField;
        set
        {
            if (SetField(ref _sortField, value))
            {
                ApplyEntriesView();
            }
        }
    }

    public ListSortDirection SortDirection
    {
        get => _sortDirection;
        set
        {
            if (SetField(ref _sortDirection, value))
            {
                OnPropertyChanged(nameof(IsSortAscending));
                ApplyEntriesView();
            }
        }
    }

    public bool IsSortAscending => SortDirection == ListSortDirection.Ascending;

    public bool CanCreateFolder => FileManager is not null && CurrentFolder is not null && !IsBusy;

    public bool CanRenameSelected => SelectedEntries.Count == 1 && SelectedEntry?.CanRename == true && !IsBusy;

    public bool CanCopySelected => SelectedEntries.Count > 0 && SelectedEntries.All(entry => entry.CanCopy) && !IsBusy;

    public bool CanMoveSelected => SelectedEntries.Count > 0 && SelectedEntries.All(entry => entry.CanMove) && !IsBusy;

    public bool CanDeleteSelected => SelectedEntries.Count > 0 && SelectedEntries.All(entry => entry.CanDelete) && !IsBusy;

    /// <summary>在管理器的逻辑根开始浏览。</summary>
    public Task SetFileManagerAsync(VirtualFileManager? manager, CancellationToken cancellationToken = default) =>
        InitializeBrowseRootAsync(manager, manager?.RootFolder.Path ?? VirtualPath.Root, cancellationToken: cancellationToken);

    /// <summary>在指定的绝对逻辑起点开始浏览，并将导航限制在该起点下。</summary>
    public Task SetFileManagerAsync(VirtualFileManager? manager, VirtualPath startPath, CancellationToken cancellationToken = default) =>
        InitializeBrowseRootAsync(manager, startPath, cancellationToken: cancellationToken);

    internal async Task InitializeBrowseRootAsync(VirtualFileManager? manager, VirtualPath startPath,
        VirtualPath? initialPath = null, CancellationToken cancellationToken = default)
    {
        _managerLifetime.Cancel();
        _managerLifetime.Dispose();
        _managerLifetime = new CancellationTokenSource();
        FileManager = manager;
        _startPath = startPath;
        _browseRoot = null;
        _relativePath = VirtualPath.RelativeRoot;
        CurrentFolder = null;
        Breadcrumbs.Clear();
        _sourceEntries.Clear();
        UpdateSelection(Array.Empty<VirtualFileSystemEntry>(), null);
        ApplyEntriesView();
        IsBusy = false;
        RefreshCommandStates();

        if (manager is not null)
        {
            await NavigateToPathAsync(initialPath ?? startPath, cancellationToken);
        }
    }

    internal void CancelPendingOperations() => _managerLifetime.Cancel();

    public Task NavigateToFolderAsync(VirtualFolderInfo folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return NavigateToPathAsync(folder.Path, cancellationToken);
    }

    /// <summary>打开绝对逻辑地址，或打开相对于当前目录的地址。</summary>
    public Task NavigateToAddressAsync(string address, CancellationToken cancellationToken = default)
    {
        if (!VirtualPath.TryParse(address, out var path))
        {
            throw new ArgumentException(ExplorerMessages.Get("InvalidAddress"), nameof(address));
        }

        return NavigateToPathAsync(path.IsAbsolute ? path : (CurrentFolder?.Path ?? _startPath).Resolve(path), cancellationToken);
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        FileManager is null ? Task.CompletedTask : NavigateToPathAsync(CurrentFolder?.Path ?? _startPath, cancellationToken);

    public Task NavigateUpAsync(CancellationToken cancellationToken = default) =>
        _relativePath.Parent is { } parent && _browseRoot is { } root
            ? NavigateToPathAsync(root.Path.Resolve(parent), cancellationToken)
            : Task.CompletedTask;

    private async Task NavigateToPathAsync(VirtualPath path, CancellationToken cancellationToken)
    {
        if (IsBusy || FileManager is not { } manager)
        {
            return;
        }

        var lifetime = _managerLifetime;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancellationToken);
        IsBusy = true;
        try
        {
            await LoadFolderAsync(manager, path, cancellation.Token);
        }
        catch (Exception exception) when (ExplorerMessages.IsFileOperationError(exception))
        {
            throw new InvalidOperationException(ExplorerMessages.Format("NavigationFailed", path, exception.Message), exception);
        }
        finally
        {
            if (ReferenceEquals(lifetime, _managerLifetime))
            {
                IsBusy = false;
            }
        }
    }

    private async Task LoadFolderAsync(VirtualFileManager manager, VirtualPath path, CancellationToken token)
    {
        var root = _browseRoot ?? (await GetFolderAsync(manager, _startPath, token));
        if (!IsWithinRoot(root.Path, path, manager.NameComparer))
        {
            throw new ArgumentException(ExplorerMessages.Get("OutsideBrowseRoot"), nameof(path));
        }

        var folder = root.Path == path && _browseRoot is null ? root : await GetFolderAsync(manager, path, token);
        if (!root.Path.TryGetRelativePath(folder.Path, out var relativePath))
        {
            throw new ArgumentException(ExplorerMessages.Get("OutsideBrowseRoot"), nameof(path));
        }

        var entries = await manager.GetEntriesAsync(folder.Path, token);
        root = relativePath.IsRoot ? folder : root;
        var breadcrumbs = await GetBreadcrumbsAsync(manager, root, folder, relativePath, token);
        token.ThrowIfCancellationRequested();
        if (CurrentFolder?.Path != folder.Path)
        {
            UpdateSelection(Array.Empty<VirtualFileSystemEntry>(), null);
        }

        _browseRoot = root;
        _relativePath = relativePath;
        CurrentFolder = folder;
        _sourceEntries.Clear();
        _sourceEntries.AddRange(entries);
        Breadcrumbs.Clear();
        foreach (var breadcrumb in breadcrumbs)
        {
            Breadcrumbs.Add(breadcrumb);
        }
        ApplyEntriesView();
    }

    private static async Task<VirtualFolderInfo> GetFolderAsync(VirtualFileManager manager, VirtualPath path, CancellationToken token) =>
        await manager.GetEntryAsync(path, token) as VirtualFolderInfo
            ?? throw new DirectoryNotFoundException(ExplorerMessages.Format("FolderUnavailable", path));

    private static bool IsWithinRoot(VirtualPath root, VirtualPath path, StringComparer nameComparer)
    {
        if (!path.IsAbsolute || path.Depth < root.Depth)
        {
            return false;
        }

        for (var index = 0; index < root.Depth; index++)
        {
            if (!nameComparer.Equals(root[index], path[index]))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<IReadOnlyList<RelativeFolderLink>> GetBreadcrumbsAsync(VirtualFileManager manager,
        VirtualFolderInfo root, VirtualFolderInfo folder, VirtualPath relativePath, CancellationToken token)
    {
        var rootLabel = root.DisplayName == root.Name ? "./" : $"./ {root.DisplayName}";
        var breadcrumbs = new List<RelativeFolderLink>(relativePath.Depth + 1)
        {
            new(rootLabel, root.Path, relativePath.IsRoot)
        };
        var path = root.Path;
        for (var index = 0; index < relativePath.Depth; index++)
        {
            token.ThrowIfCancellationRequested();
            path = path.Append(relativePath[index]);
            var isCurrent = index == relativePath.Depth - 1;
            var name = isCurrent ? folder.DisplayName : Breadcrumbs.FirstOrDefault(link => link.Path == path)?.Name;
            name ??= (await GetFolderAsync(manager, path, token)).DisplayName;
            breadcrumbs.Add(new RelativeFolderLink(name, path, isCurrent));
        }

        return breadcrumbs;
    }

    public async Task OpenEntryAsync(VirtualFileSystemEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry is VirtualFolderInfo folder)
        {
            await NavigateToFolderAsync(folder, cancellationToken);
        }
    }

    public Task CreateFolderAsync(string folderName, CancellationToken cancellationToken = default)
    {
        var path = RequireCurrentPath().Append(folderName);
        return ExecuteChangesAsync(new[] { path }, "CreateFolder", async (manager, target, token) =>
            (await manager.CreateFolderAsync(target, token)).Path, cancellationToken);
    }

    public Task RenameSelectedAsync(string newName, CancellationToken cancellationToken = default)
    {
        var entry = GetSingleSelectedEntry("请先选择一个要重命名的项目。");
        var parent = entry.Path.Parent ?? throw new InvalidOperationException(ExplorerMessages.Get("NoDirectoryContext"));
        var target = parent.Append(newName);
        return ExecuteChangesAsync(new[] { entry.Path }, "Rename", async (manager, source, token) =>
            source == target ? source : (await manager.MoveAsync(source, target, token)).Path, cancellationToken);
    }

    public Task CopySelectedAsync(VirtualFolderInfo targetFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetFolder);
        ValidateTargetFolder(targetFolder);
        var entries = GetSelectedEntriesSnapshot("请先选择要复制的项目。").ToDictionary(entry => entry.Path);
        return ExecuteChangesAsync(entries.Keys, "Copy", async (manager, source, token) =>
        {
            var entry = entries[source];
            var target = await FindCopyTargetAsync(manager, targetFolder.Path, entry, token);
            return (await manager.CopyAsync(source, target, token)).Path;
        }, cancellationToken);
    }

    public Task MoveSelectedAsync(VirtualFolderInfo targetFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetFolder);
        ValidateTargetFolder(targetFolder);
        var entries = GetSelectedEntriesSnapshot("请先选择要移动的项目。").ToDictionary(entry => entry.Path);
        return ExecuteChangesAsync(entries.Keys, "Move", async (manager, source, token) =>
            source.Parent == targetFolder.Path ? source : (await manager.MoveAsync(source, targetFolder.Path.Append(entries[source].Name), token)).Path,
            cancellationToken);
    }

    /// <summary>删除所选条目；调用方须先确认递归删除。</summary>
    public Task DeleteSelectedAsync(CancellationToken cancellationToken = default)
    {
        var entries = GetSelectedEntriesSnapshot("请先选择要删除的项目。").ToDictionary(entry => entry.Path);
        return ExecuteChangesAsync(entries.Keys, "Delete", async (manager, path, token) =>
        {
            var entry = entries[path];
            await manager.DeleteAsync(path, recursive: entry is VirtualFolderInfo, expected: entry, token: token);
            return null;
        }, cancellationToken);
    }

    private void ValidateTargetFolder(VirtualFolderInfo folder)
    {
        if (_browseRoot is { } root && !root.Path.TryGetRelativePath(folder.Path, out _))
        {
            throw new ArgumentException(ExplorerMessages.Get("OutsideBrowseRoot"), nameof(folder));
        }
    }

    private static async Task<VirtualPath> FindCopyTargetAsync(VirtualFileManager manager, VirtualPath directory,
        VirtualFileSystemEntry entry, CancellationToken token)
    {
        var target = directory.Append(entry.Name);
        if (await manager.GetEntryAsync(target, token) is null)
        {
            return target;
        }

        var extension = entry is VirtualFileInfo ? Path.GetExtension(entry.Name) : string.Empty;
        var baseName = entry.Name[..(entry.Name.Length - extension.Length)];
        for (var index = 2; index < int.MaxValue; index++)
        {
            token.ThrowIfCancellationRequested();
            var name = index == 2 ? ExplorerMessages.Format("CopyName", baseName, extension)
                : ExplorerMessages.Format("NumberedCopyName", baseName, extension, index);
            target = directory.Append(name);
            if (await manager.GetEntryAsync(target, token) is null)
            {
                return target;
            }
        }

        throw new IOException(ExplorerMessages.Format("CopyNameUnavailable", directory, entry.Name));
    }

    private VirtualPath RequireCurrentPath() => CurrentFolder?.Path
        ?? throw new InvalidOperationException(ExplorerMessages.Get("NoDirectoryContext"));

    private async Task ExecuteChangesAsync(IEnumerable<VirtualPath> paths, string operation,
        Func<VirtualFileManager, VirtualPath, CancellationToken, Task<VirtualPath?>> changeAsync, CancellationToken cancellationToken)
    {
        if (IsBusy || FileManager is not { } manager)
        {
            throw new InvalidOperationException(ExplorerMessages.Get("NoDirectoryContext"));
        }

        var currentPath = RequireCurrentPath();
        var lifetime = _managerLifetime;
        var lifetimeToken = lifetime.Token;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, cancellationToken);
        var selectedPaths = new List<VirtualPath>();
        var completed = 0;
        Exception? failure = null;
        IsBusy = true;
        try
        {
            foreach (var path in paths)
            {
                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (await changeAsync(manager, path, cancellation.Token) is { } result && result.Parent == currentPath)
                    {
                        selectedPaths.Add(result);
                    }
                    completed++;
                }
                catch (OperationCanceledException exception) when (cancellation.IsCancellationRequested)
                {
                    failure = new OperationCanceledException(ExplorerMessages.Format("ChangeCanceled", completed, path), exception, cancellation.Token);
                    break;
                }
                catch (Exception exception) when (ExplorerMessages.IsFileOperationError(exception))
                {
                    failure = new InvalidOperationException(ExplorerMessages.Format("ChangeFailed", ExplorerMessages.Get(operation), path, completed, exception.Message), exception);
                    break;
                }
            }

            if (completed > 0 && !lifetimeToken.IsCancellationRequested)
            {
                try
                {
                    await LoadFolderAsync(manager, currentPath, lifetimeToken);
                    if (selectedPaths.Count > 0)
                    {
                        RestoreSelection(selectedPaths);
                    }
                }
                catch (Exception exception) when (ExplorerMessages.IsFileOperationError(exception))
                {
                    var message = ExplorerMessages.Format("ReloadFailed", currentPath, completed, exception.Message);
                    failure = failure is null ? new InvalidOperationException(message, exception)
                        : new InvalidOperationException(failure.Message + Environment.NewLine + message, new AggregateException(failure, exception));
                }
            }

            if (failure is not null)
            {
                throw failure;
            }
        }
        finally
        {
            if (ReferenceEquals(lifetime, _managerLifetime))
            {
                IsBusy = false;
            }
        }
    }

    public void UpdateSelection(IReadOnlyList<VirtualFileSystemEntry> selectedEntries, VirtualFileSystemEntry? selectedEntry)
    {
        ArgumentNullException.ThrowIfNull(selectedEntries);

        SelectedEntries.Clear();
        foreach (var entry in selectedEntries.DistinctBy(entry => entry.Path))
        {
            SelectedEntries.Add(entry);
        }

        SelectedEntry = SelectedEntries.FirstOrDefault(entry => entry.Path == selectedEntry?.Path) ?? SelectedEntries.FirstOrDefault();
        UpdateEntriesChangedState();
        SelectionUpdated?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenEntryInternalAsync(object? parameter)
    {
        await OpenEntryAsync(parameter as VirtualFileSystemEntry ?? SelectedEntry);
    }

    private async Task NavigateBreadcrumbAsync(object? parameter)
    {
        if (parameter is RelativeFolderLink link)
        {
            await NavigateToPathAsync(link.Path, default);
        }
    }

    private void ApplyEntriesView()
    {
        var selectionPaths = SelectedEntries.Select(entry => entry.Path).ToHashSet();
        var primaryPath = SelectedEntry?.Path;

        IEnumerable<VirtualFileSystemEntry> entries = _sourceEntries;
        entries = EntryFilter switch
        {
            FileExplorerEntryFilter.FoldersOnly => entries.Where(entry => entry is VirtualFolderInfo),
            FileExplorerEntryFilter.FilesOnly => entries.Where(entry => entry is VirtualFileInfo),
            _ => entries,
        };

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            entries = entries.Where(entry => MatchesSearch(entry, SearchText));
        }

        entries = ApplySort(entries);

        IsUpdatingEntries = true;
        try
        {
            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(entry);
            }
        }
        finally
        {
            IsUpdatingEntries = false;
        }

        var visibleSelectedEntries = Entries.Where(entry => selectionPaths.Contains(entry.Path)).ToList();
        var primarySelection = visibleSelectedEntries.FirstOrDefault(entry => entry.Path == primaryPath);
        UpdateSelection(visibleSelectedEntries, primarySelection);
        UpdateStatus();
    }

    private IEnumerable<VirtualFileSystemEntry> ApplySort(IEnumerable<VirtualFileSystemEntry> entries)
    {
        var byKind = entries.OrderBy(entry => entry.EntryType);
        var byField = SortField switch
        {
            FileExplorerSortField.Type => byKind.ThenBy(EntryDisplayConverter.GetDisplayType, StringComparer.CurrentCultureIgnoreCase),
            FileExplorerSortField.Size => byKind.ThenBy(entry => (entry as VirtualFileInfo)?.Length),
            FileExplorerSortField.ModifiedTime => byKind.ThenBy(entry => entry.LastWriteTime),
            FileExplorerSortField.CreatedTime => byKind.ThenBy(entry => entry.CreatedTime),
            _ => byKind,
        };
        var orderedEntries = byField.ThenBy(EntryDisplayConverter.GetDisplayName, StringComparer.CurrentCultureIgnoreCase);

        return SortDirection == ListSortDirection.Ascending ? orderedEntries : orderedEntries.Reverse();
    }

    private static bool MatchesSearch(VirtualFileSystemEntry entry, string searchText)
    {
        return EntryDisplayConverter.GetDisplayName(entry).Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
               || EntryDisplayConverter.GetDisplayType(entry).Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
               || entry.Path.ToString().Contains(searchText, StringComparison.CurrentCultureIgnoreCase);
    }

    private void RestoreSelection(IEnumerable<VirtualPath> paths)
    {
        var selectedPaths = paths.ToHashSet();
        var selectedEntries = Entries.Where(entry => selectedPaths.Contains(entry.Path)).ToList();
        UpdateSelection(selectedEntries, selectedEntries.FirstOrDefault());
    }

    private List<VirtualFileSystemEntry> GetSelectedEntriesSnapshot(string errorMessage)
    {
        if (SelectedEntries.Count == 0)
        {
            throw new InvalidOperationException(errorMessage);
        }

        return SelectedEntries.ToList();
    }

    private VirtualFileSystemEntry GetSingleSelectedEntry(string errorMessage)
    {
        var entries = GetSelectedEntriesSnapshot(errorMessage);
        if (entries.Count != 1)
        {
            throw new InvalidOperationException("当前操作仅支持单项选择。");
        }

        return entries[0];
    }

    private void UpdateStatus()
    {
        var folderCount = Entries.Count(entry => entry is VirtualFolderInfo);
        var fileCount = Entries.Count - folderCount;
        StatusText = FileManager is null ? "未设置文件管理器" :
            $"当前目录：{CurrentFolderPath}    可见文件夹：{folderCount}    可见文件：{fileCount}    总条目：{_sourceEntries.Count}";
        RefreshCommandStates();
    }

    private void UpdateEntriesChangedState()
    {
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(CanCreateFolder));
        OnPropertyChanged(nameof(CanRenameSelected));
        OnPropertyChanged(nameof(CanCopySelected));
        OnPropertyChanged(nameof(CanMoveSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
    }

    private void RefreshCommandStates()
    {
        _refreshCommand.RaiseCanExecuteChanged();
        _navigateUpCommand.RaiseCanExecuteChanged();
        _openEntryCommand.RaiseCanExecuteChanged();
        _navigateBreadcrumbCommand.RaiseCanExecuteChanged();
        _switchToTileViewCommand.RaiseCanExecuteChanged();
        _switchToDetailsViewCommand.RaiseCanExecuteChanged();
        UpdateEntriesChangedState();
    }
}
