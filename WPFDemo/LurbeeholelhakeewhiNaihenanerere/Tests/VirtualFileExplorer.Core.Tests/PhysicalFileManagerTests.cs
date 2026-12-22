using System.Text;
using VirtualFileExplorer.Core.PhysicalFileManagers;
using Xunit;

namespace VirtualFileExplorer.Core.Tests;

public class PhysicalFileManagerTests
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public async Task LinkedMountSupportsCopyAndDeletion()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source"));
        var target = Directory.CreateDirectory(Path.Combine(_root, "target"));
        var alias = Directory.CreateSymbolicLink(Path.Combine(_root, "alias"), target.FullName);
        File.WriteAllText(Path.Combine(source.FullName, "new"), "new");
        File.WriteAllText(Path.Combine(target.FullName, "old"), "old");
        var manager = new PhysicalFileManager(new Dictionary<string, string>
        {
            ["source"] = source.FullName,
            ["target"] = alias.FullName + Path.DirectorySeparatorChar
        });

        await manager.ValidateSyncRootsAsync(VirtualPath.Parse("/source"), VirtualPath.Parse("/target"));
        await manager.CopyAsync(VirtualPath.Parse("/source/new"), VirtualPath.Parse("/target/new"));
        await manager.DeleteAsync(VirtualPath.Parse("/target/old"), false);

        Assert.Equal(new[] { "new" }, target.EnumerateFiles().Select(file => file.Name));
    }

    [Fact]
    public async Task LinkedAncestorCannotHideOverlappingRoots()
    {
        var real = Directory.CreateDirectory(Path.Combine(_root, "real"));
        Directory.CreateDirectory(Path.Combine(real.FullName, "nested"));
        var alias = Directory.CreateSymbolicLink(Path.Combine(_root, "alias"), real.FullName);
        var manager = new PhysicalFileManager(new Dictionary<string, string>
        {
            ["source"] = real.FullName,
            ["target"] = Path.Combine(alias.FullName, "nested")
        });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.ValidateSyncRootsAsync(VirtualPath.Parse("/source"), VirtualPath.Parse("/target")));

        Assert.Contains("相互包含", error.Message);
    }

    [Fact]
    public async Task LinksBelowAMountAreNotFollowed()
    {
        var selected = Directory.CreateDirectory(Path.Combine(_root, "selected"));
        File.WriteAllText(Path.Combine(_root, "secret"), "secret");
        Directory.CreateSymbolicLink(Path.Combine(selected.FullName, "outside"), _root);
        var manager = new PhysicalFileManager(selected.FullName);

        await Assert.ThrowsAsync<IOException>(() => manager.OpenReadAsync(VirtualPath.Parse("/outside/secret")));
    }

    [Fact]
    public async Task AChangedMountIsNotUsed()
    {
        var selected = Directory.CreateDirectory(Path.Combine(_root, "selected"));
        var other = Directory.CreateDirectory(Path.Combine(_root, "other"));
        var alias = Directory.CreateSymbolicLink(Path.Combine(_root, "alias"), selected.FullName);
        var manager = new PhysicalFileManager(alias.FullName);
        Directory.Delete(alias.FullName);
        Directory.CreateSymbolicLink(alias.FullName, other.FullName);

        await Assert.ThrowsAsync<IOException>(() => manager.CreateFolderAsync(VirtualPath.Parse("/new")));
    }

    [Fact]
    public async Task WriteRechecksTargetAfterBeforeCommit()
    {
        var manager = new PhysicalFileManager(_root);
        var target = VirtualPath.Parse("/file");
        var physical = Path.Combine(_root, "file");
        File.WriteAllText(physical, "old");
        var expected = await manager.GetEntryAsync(target);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("new"));

        var error = await Record.ExceptionAsync(() => manager.WriteFileAsync(target, input, expected, true, null, null,
            token => File.WriteAllTextAsync(physical, "concurrent update", token)));

        Assert.IsType<IOException>(error);
    }

    [Fact]
    public async Task CanceledWriteLeavesOnlyTheOriginalFile()
    {
        var manager = new PhysicalFileManager(_root);
        var target = VirtualPath.Parse("/file");
        var physical = Path.Combine(_root, "file");
        File.WriteAllText(physical, "old");
        var expected = await manager.GetEntryAsync(target);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("new"));
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.WriteFileAsync(target, input, expected, true, null, null,
            _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));

        Assert.Equal(new[] { "old" }, Directory.EnumerateFiles(_root).Select(File.ReadAllText));
    }

    [Fact]
    public async Task ReplacementUsesStagedContent()
    {
        var manager = new PhysicalFileManager(_root);
        var target = VirtualPath.Parse("/file");
        var physical = Path.Combine(_root, "file");
        File.WriteAllText(physical, "old");
        var expected = await manager.GetEntryAsync(target);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("replacement"));

        await manager.WriteFileAsync(target, input, expected, true, null, null, null);

        Assert.Equal("replacement", File.ReadAllText(physical));
    }

    [Fact]
    public async Task DirectoryCopyAndMovePreserveContents()
    {
        var manager = new PhysicalFileManager(_root);
        var source = VirtualPath.Parse("/source");
        var file = source.Append("file");
        await manager.CreateFolderAsync(source);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("content"));
        await manager.WriteFileAsync(file, input, null, false, null, null, null);
        var copy = await manager.CopyAsync(source, VirtualPath.Parse("/copy"));
        var moved = await manager.MoveAsync(copy.Path, VirtualPath.Parse("/moved"));
        await using var output = await manager.OpenReadAsync(moved.Path.Append("file"));
        using var reader = new StreamReader(output);

        Assert.Equal("content", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task NonRecursiveDeleteRejectsNonEmptyDirectory()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "folder"));
        File.WriteAllText(Path.Combine(directory.FullName, "file"), "content");
        var manager = new PhysicalFileManager(_root);

        await Assert.ThrowsAsync<IOException>(() => manager.DeleteAsync(VirtualPath.Parse("/folder"), false));
    }
}
