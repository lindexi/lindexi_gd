using System.IO;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.TestSupport;
using VirtualFileExplorer.ViewModels;
using Xunit;

namespace VirtualFileExplorer.IntegrationTests;

public class MemoryFileExplorerTests
{
    [Fact]
    public async Task WhenCreatingAndRenamingFolderThenBrowserShowsRenamedFolder()
    {
        var manager = new MemoryFileManager();
        var browser = new FileExplorerViewModel();
        await browser.SetFileManagerAsync(manager);
        await browser.CreateFolderAsync("drafts");
        var folder = Assert.Single(browser.Entries);
        browser.UpdateSelection([folder], folder);

        await browser.RenameSelectedAsync("documents");

        Assert.Equal(VirtualPath.Root.Append("documents"), Assert.Single(browser.Entries).Path);
    }

    [Fact]
    public async Task WhenCopyingFolderThenBrowserCanNavigateToCopiedChild()
    {
        var (browser, source, target) = await CreateTreeAsync();
        browser.UpdateSelection([source], source);

        await browser.CopySelectedAsync(target);
        await browser.NavigateToAddressAsync("./target/source/child");

        Assert.Equal("note.txt", Assert.Single(browser.Entries).Name);
    }

    [Fact]
    public async Task WhenMovingFolderThenBrowserNoLongerShowsItAtItsOriginalLocation()
    {
        var (browser, source, target) = await CreateTreeAsync();
        browser.UpdateSelection([source], source);

        await browser.MoveSelectedAsync(target);

        Assert.Equal(target.Path, Assert.Single(browser.Entries).Path);
        await browser.NavigateToAddressAsync("./target/source/child");
        Assert.Equal("note.txt", Assert.Single(browser.Entries).Name);
    }

    [Fact]
    public async Task WhenDeletingNonEmptyFolderThenBrowserCanNoLongerOpenItsDescendants()
    {
        var (browser, source, target) = await CreateTreeAsync();
        browser.UpdateSelection([source], source);

        await browser.DeleteSelectedAsync();

        Assert.Equal(target.Path, Assert.Single(browser.Entries).Path);
        await Assert.ThrowsAsync<InvalidOperationException>(() => browser.NavigateToAddressAsync("./source/child"));
    }

    private static async Task<(FileExplorerViewModel Browser, VirtualFolderInfo Source, VirtualFolderInfo Target)> CreateTreeAsync()
    {
        var manager = new MemoryFileManager();
        var root = manager.RootFolder.Path;
        var source = await manager.CreateFolderAsync(root.Append("source"));
        var target = await manager.CreateFolderAsync(root.Append("target"));
        var child = await manager.CreateFolderAsync(source.Path.Append("child"));
        using var content = new MemoryStream([1, 2, 3]);
        await manager.WriteFileAsync(child.Path.Append("note.txt"), content, null, overwrite: false, null, null, null);
        var browser = new FileExplorerViewModel();
        await browser.SetFileManagerAsync(manager);
        return (browser, source, target);
    }
}
