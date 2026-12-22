using System.IO;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.Core.PhysicalFileManagers;
using VirtualFileExplorer.TestSupport;
using Xunit;

namespace VirtualFileExplorer.IntegrationTests;

public class VirtualFileManagerContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenCreatingFolderThenEnumerationReturnsItsLogicalPath(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        var folder = root.Append("documents");
        await manager.CreateFolderAsync(folder);
        await manager.CreateFolderAsync(folder.Append("nested"));

        var entry = Assert.Single(await manager.GetEntriesAsync(root));

        Assert.Equal(folder, Assert.IsType<VirtualFolderInfo>(entry).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenRenamingCopyingMovingAndDeletingThenOnlyRenamedFileRemains(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        var copyFolder = await manager.CreateFolderAsync(root.Append("copy"));
        var moveFolder = await manager.CreateFolderAsync(root.Append("move"));
        var file = root.Append("sample.txt");
        byte[] content = [1, 2, 3];
        await WriteAsync(manager, file, content);

        var renamed = await manager.MoveAsync(file, root.Append("renamed.txt"));
        var copied = await manager.CopyAsync(renamed.Path, copyFolder.Path.Append(renamed.Name));
        var moved = await manager.MoveAsync(copied.Path, moveFolder.Path.Append(copied.Name));
        Assert.Equal(content, await ReadAsync(manager, moved.Path));
        await manager.DeleteAsync(moved.Path, recursive: false, expected: moved);

        var entries = await Task.WhenAll(new[] { root, copyFolder.Path, moveFolder.Path }.Select(path => manager.GetEntriesAsync(path)));
        Assert.Equal(root.Append("renamed.txt"), Assert.Single(entries.SelectMany(list => list).OfType<VirtualFileInfo>()).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTransferringFolderThenNestedContentSurvivesAndCanBeDeletedRecursively(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        var source = root.Append("source");
        var copy = root.Append("copy");
        var destination = root.Append("destination");
        await manager.CreateFolderAsync(source);
        var child = await manager.CreateFolderAsync(source.Append("child"));
        await WriteAsync(manager, child.Path.Append("file.bin"), [1, 2]);

        await manager.CopyAsync(source, copy);
        await manager.MoveAsync(copy, destination);
        await Assert.ThrowsAsync<IOException>(() => manager.DeleteAsync(destination, recursive: false));
        await manager.DeleteAsync(source, recursive: true);

        Assert.Equal(destination, Assert.Single(await manager.GetEntriesAsync(root)).Path);
        Assert.Equal(new byte[] { 1, 2 }, await ReadAsync(manager, destination.Append("child").Append("file.bin")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenOverwritingThenNewBytesAndRequestedTimestampAreCommitted(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var path = manager.RootFolder.Path.Append("file.bin");
        var previous = await WriteAsync(manager, path, [1]);
        var modified = new DateTimeOffset(2024, 1, 2, 3, 4, 6, TimeSpan.Zero);
        using var input = new MemoryStream([2, 3]);

        await manager.WriteFileAsync(path, input, previous, overwrite: true, null, null, async _ =>
        {
            Assert.Equal(new byte[] { 1 }, await ReadAsync(manager, path));
        });
        await manager.SetTimesAsync(path, created: null, modified: modified);

        var actual = Assert.IsType<VirtualFileInfo>(await manager.GetEntryAsync(path));
        Assert.Equal((2L, modified), (actual.Length, actual.LastWriteTime));
        Assert.Equal(new byte[] { 2, 3 }, await ReadAsync(manager, path));
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTargetChangesBeforeCommitThenWriteDoesNotReplaceIt(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        var path = root.Append("file.bin");
        using var input = new MemoryStream([1]);

        await Assert.ThrowsAsync<IOException>(() => manager.WriteFileAsync(path, input, null, overwrite: false, null, null,
            async _ => { await WriteAsync(manager, path, [2]); }));

        Assert.Equal(path, Assert.Single(await manager.GetEntriesAsync(root)).Path);
        Assert.Equal(new byte[] { 2 }, await ReadAsync(manager, path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenDeletingWithStaleSnapshotThenCurrentFileRemains(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var path = manager.RootFolder.Path.Append("file.bin");
        var previous = await WriteAsync(manager, path, [1]);
        using var content = new MemoryStream([2, 3]);
        await manager.WriteFileAsync(path, content, previous, overwrite: true, null, null, null);

        await Assert.ThrowsAsync<IOException>(() => manager.DeleteAsync(path, recursive: false, expected: previous));

        Assert.Equal(new byte[] { 2, 3 }, await ReadAsync(manager, path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenCancellingBeforeCommitThenNoFileIsCreated(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        using var cancellation = new CancellationTokenSource();
        using var input = new MemoryStream([1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.WriteFileAsync(root.Append("file.bin"), input,
            null, overwrite: false, null, null, _ =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            }, cancellation.Token));

        Assert.Empty(await manager.GetEntriesAsync(root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenValidatingSyncRootsThenDisjointDirectoriesAreAllowedButNestedDirectoriesAreRejected(bool inMemory)
    {
        var manager = CreateManager(inMemory);
        var root = manager.RootFolder.Path;
        var source = await manager.CreateFolderAsync(root.Append("source"));
        var target = await manager.CreateFolderAsync(root.Append("target"));
        var nested = await manager.CreateFolderAsync(source.Path.Append("nested"));

        await manager.ValidateSyncRootsAsync(source.Path, target.Path);

        await Assert.ThrowsAsync<IOException>(() => manager.ValidateSyncRootsAsync(source.Path, nested.Path));
    }

    private static VirtualFileManager CreateManager(bool inMemory) => inMemory
        ? new MemoryFileManager()
        : new PhysicalFileManager(IntegrationTestDirectory.Create());

    private static async Task<VirtualFileInfo> WriteAsync(VirtualFileManager manager, VirtualPath path, byte[] content)
    {
        using var input = new MemoryStream(content);
        return await manager.WriteFileAsync(path, input, null, overwrite: false, null, null, null);
    }

    private static async Task<byte[]> ReadAsync(VirtualFileManager manager, VirtualPath path)
    {
        await using var input = await manager.OpenReadAsync(path);
        using var output = new MemoryStream();
        await input.CopyToAsync(output);
        return output.ToArray();
    }
}
