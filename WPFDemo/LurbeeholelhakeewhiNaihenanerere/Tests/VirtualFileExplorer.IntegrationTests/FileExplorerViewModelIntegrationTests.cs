using System.ComponentModel;
using System.IO;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.Core.PhysicalFileManagers;
using VirtualFileExplorer.ViewModels;
using Xunit;

namespace VirtualFileExplorer.IntegrationTests;

public class FileExplorerViewModelIntegrationTests
{
    [Fact]
    public async Task WhenSearchFilterAndSortAreAppliedThenEntriesReflectRequestedView()
    {
        var rootPath = IntegrationTestDirectory.Create();
        Directory.CreateDirectory(Path.Combine(rootPath, "albums"));
        await File.WriteAllTextAsync(Path.Combine(rootPath, "annual-report.log"), "a");
        await File.WriteAllTextAsync(Path.Combine(rootPath, "alpha.txt"), "b");
        await File.WriteAllTextAsync(Path.Combine(rootPath, "notes.txt"), "c");

        var viewModel = new FileExplorerViewModel
        {
            DisplayMode = FileExplorerDisplayMode.Details,
            EntryFilter = FileExplorerEntryFilter.FilesOnly,
            SortField = FileExplorerSortField.Name,
            SortDirection = ListSortDirection.Descending,
            SearchText = "a"
        };

        await viewModel.SetFileManagerAsync(new PhysicalFileManager(rootPath, "测试目录"));

        Assert.Equal(new[] { "annual-report.log", "alpha.txt" }, viewModel.Entries.Select(entry => entry.Name).ToArray());
    }

    [Fact]
    public async Task WhenMultipleEntriesAreSelectedThenDeleteSelectedAsyncRemovesAll()
    {
        var rootPath = IntegrationTestDirectory.Create();
        await File.WriteAllTextAsync(Path.Combine(rootPath, "first.txt"), "1");
        await File.WriteAllTextAsync(Path.Combine(rootPath, "second.txt"), "2");

        var manager = new PhysicalFileManager(rootPath, "测试目录");
        var viewModel = new FileExplorerViewModel();
        await viewModel.SetFileManagerAsync(manager);
        var entries = viewModel.Entries.OfType<VirtualFileInfo>().ToList();
        viewModel.UpdateSelection(entries, entries[0]);

        await viewModel.DeleteSelectedAsync();
        var remainingEntries = await manager.GetEntriesAsync(manager.RootFolder.Path);

        Assert.Empty(remainingEntries);
    }

    [Fact]
    public async Task WhenNavigatingUpThenNavigationStopsAtBrowseRoot()
    {
        var (viewModel, browseRoot) = await CreateScopedExplorerAsync();
        await viewModel.NavigateToAddressAsync("./child");

        await viewModel.NavigateUpAsync();
        await viewModel.NavigateUpAsync();

        Assert.Equal(browseRoot, viewModel.CurrentFolder?.Path);
    }

    [Fact]
    public async Task WhenOpeningRelativeAddressThenBreadcrumbsStartAtBrowseRoot()
    {
        var (viewModel, browseRoot) = await CreateScopedExplorerAsync();
        var child = browseRoot.Append("child");
        var nested = child.Append("nested");

        await viewModel.NavigateToAddressAsync("./child");
        await viewModel.NavigateToAddressAsync("./nested");

        Assert.Equal(new[] { ("./", browseRoot, false), ("child", child, false), ("nested", nested, true) },
            viewModel.Breadcrumbs.Select(link => (link.Name, link.Path, link.IsCurrent)));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/workspace-other")]
    [InlineData("/workspace/../workspace-other")]
    public async Task WhenAbsoluteAddressEscapesBrowseRootThenNavigationIsRejected(string address)
    {
        var (viewModel, _) = await CreateScopedExplorerAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.NavigateToAddressAsync(address));

        Assert.IsType<ArgumentException>(exception.InnerException);
    }

    [Theory]
    [InlineData("./missing", typeof(InvalidOperationException))]
    [InlineData("./note.txt", typeof(InvalidOperationException))]
    [InlineData("./../workspace-other", typeof(ArgumentException))]
    [InlineData("//workspace", typeof(ArgumentException))]
    public async Task WhenNavigationFailsThenPreviousViewAndSelectionRemain(string address, Type exceptionType)
    {
        var (viewModel, _) = await CreateScopedExplorerAsync();
        var selected = Assert.Single(viewModel.Entries.OfType<VirtualFileInfo>());
        viewModel.UpdateSelection(new[] { selected }, selected);
        var before = CaptureView(viewModel);

        await Assert.ThrowsAsync(exceptionType, () => viewModel.NavigateToAddressAsync(address));

        Assert.Equal(before, CaptureView(viewModel));
    }

    [Fact]
    public async Task WhenDirectoryDisappearsThenFailedRefreshPreservesCurrentView()
    {
        var (viewModel, browseRoot) = await CreateScopedExplorerAsync();
        var child = browseRoot.Append("child");
        await viewModel.NavigateToAddressAsync("./child");
        var before = CaptureView(viewModel);
        var manager = Assert.IsType<PhysicalFileManager>(viewModel.FileManager);
        await manager.DeleteAsync(child, recursive: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.RefreshAsync());

        Assert.Equal(before, CaptureView(viewModel));
    }

    [Fact]
    public async Task WhenNavigationIsCanceledThenPreviousViewRemains()
    {
        var (viewModel, _) = await CreateScopedExplorerAsync();
        var before = CaptureView(viewModel);
        var token = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => viewModel.NavigateToAddressAsync("./child", token));

        Assert.Equal(before, CaptureView(viewModel));
    }

    [Fact]
    public async Task WhenRenamingSelectedEntryThenSelectionUsesReturnedLogicalPath()
    {
        var (viewModel, browseRoot) = await CreateScopedExplorerAsync();
        var selected = Assert.Single(viewModel.Entries.OfType<VirtualFileInfo>());
        viewModel.UpdateSelection(new[] { selected }, selected);

        await viewModel.RenameSelectedAsync("renamed.txt");

        Assert.Equal(browseRoot.Append("renamed.txt"), Assert.Single(viewModel.SelectedEntries).Path);
    }

    private static async Task<(FileExplorerViewModel ViewModel, VirtualPath BrowseRoot)> CreateScopedExplorerAsync()
    {
        var directory = IntegrationTestDirectory.Create();
        Directory.CreateDirectory(Path.Combine(directory, "workspace", "child", "nested"));
        Directory.CreateDirectory(Path.Combine(directory, "workspace-other"));
        await File.WriteAllTextAsync(Path.Combine(directory, "workspace", "note.txt"), "test");
        var viewModel = new FileExplorerViewModel();
        var browseRoot = VirtualPath.Root.Append("workspace");
        await viewModel.SetFileManagerAsync(new PhysicalFileManager(directory), browseRoot);
        return (viewModel, browseRoot);
    }

    private static object?[] CaptureView(FileExplorerViewModel viewModel) => new object?[]
    {
        viewModel.CurrentFolder,
        viewModel.Entries.ToArray(),
        viewModel.Breadcrumbs.ToArray(),
        viewModel.SelectedEntry,
        viewModel.SelectedEntries.ToArray(),
        viewModel.StatusText,
        viewModel.IsBusy,
    };
}
