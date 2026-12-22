using VirtualFileExplorer.Core;
using VirtualFileExplorer.TestSupport;
using Xunit;

namespace FolderSync.Core.Tests;

public class VirtualSyncPlanTests
{
    private readonly VirtualPath source = VirtualPath.Root.Append("source");
    private readonly VirtualPath target = VirtualPath.Root.Append("target");

    [Fact]
    public async Task UnknownFileLengthStillReportsBytesCopied()
    {
        var manager = await CreateManagerAsync();
        manager.SeedFileWithUnknownLength(source.Append("file"), [1, 2, 3]);
        var plan = await SyncPlan.CompareAsync(manager, source, target, "", false, CancellationToken.None);
        List<SyncProgress> progress = [];

        await plan.ApplyAsync(CancellationToken.None, progress.Add);

        Assert.Contains(new SyncProgress(SyncStage.Copy, VirtualPath.RelativeRoot.Append("file"), 0, 1, 3), progress);
    }

    [Fact]
    public async Task CopyRefreshesPreviewFromCommittedTargetSnapshot()
    {
        var manager = await CreateManagerAsync();
        manager.SeedFileWithUnknownLength(source.Append("file"), [1, 2, 3]);
        var plan = await SyncPlan.CompareAsync(manager, source, target, "", false, CancellationToken.None);

        await plan.ApplyAsync(CancellationToken.None);

        Assert.Equal(3L, Assert.IsType<VirtualFileInfo>(Assert.Single(plan.Items).Right).Length);
    }

    [Theory]
    [InlineData(false, Change.Replace)]
    [InlineData(true, Change.Equal)]
    public async Task UnknownMetadataRequiresContentComparisonToProveEquality(bool compareContent, Change expected)
    {
        var manager = await CreateManagerAsync();
        manager.SeedFileWithUnknownLength(source.Append("file"), [1, 2, 3]);
        manager.SeedFileWithUnknownLength(target.Append("file"), [1, 2, 3]);
        var plan = await SyncPlan.CompareAsync(manager, source, target, "", compareContent, CancellationToken.None);

        Assert.Equal(expected, Assert.Single(plan.Items).Action);
    }

    [Fact]
    public async Task CaseSensitiveManagerKeepsDistinctNames()
    {
        var manager = await CreateManagerAsync();
        manager.SeedFileWithUnknownLength(source.Append("file"), [1]);
        manager.SeedFileWithUnknownLength(target.Append("FILE"), [1]);

        var plan = await SyncPlan.CompareAsync(manager, source, target, "", true, CancellationToken.None);
        Assert.Equal((1, 1), plan.CountSelected());
    }

    [Fact]
    public async Task SourceChangeWhileStagingPreventsCommit()
    {
        var manager = await CreateManagerAsync();
        var from = source.Append("file");
        var destination = target.Append("file");
        manager.SeedFileWithUnknownLength(from, [1, 2, 3]);
        var plan = await SyncPlan.CompareAsync(manager, source, target, "", false, CancellationToken.None);
        manager.Staged = () => manager.SeedFileWithUnknownLength(from, [4], DateTimeOffset.UnixEpoch);

        await Assert.ThrowsAsync<IOException>(() => plan.ApplyAsync(CancellationToken.None));
        Assert.Null(await manager.GetEntryAsync(destination));
    }

    [Fact]
    public async Task WhenApplyingTreeChangesThenTargetMatchesSource()
    {
        var manager = await CreateManagerAsync();
        var sourceTree = source.Append("tree");
        var targetTree = target.Append("tree");
        var added = sourceTree.Append("added");
        var obsolete = targetTree.Append("obsolete");
        var modified = DateTimeOffset.UnixEpoch;
        await manager.CreateFolderAsync(sourceTree);
        await manager.CreateFolderAsync(targetTree);
        await manager.CreateFolderAsync(added);
        await manager.CreateFolderAsync(obsolete);
        manager.SeedFileWithUnknownLength(added.Append("new.bin"), [1, 2]);
        manager.SeedFileWithUnknownLength(sourceTree.Append("replace.bin"), [3, 4]);
        manager.SeedFileWithUnknownLength(targetTree.Append("replace.bin"), [5, 6]);
        manager.SeedFileWithUnknownLength(obsolete.Append("old.bin"), [7]);
        await manager.SetTimesAsync(added, null, modified);
        var plan = await SyncPlan.CompareAsync(manager, source, target, "", true, CancellationToken.None);

        await plan.ApplyAsync(CancellationToken.None);

        var freshPlan = await SyncPlan.CompareAsync(manager, source, target, "", true, CancellationToken.None);
        Assert.Equal(Change.Equal, Assert.Single(freshPlan.Items).Action);
        Assert.Equal(Change.Equal, Assert.Single(plan.Items).Action);
        Assert.Equal(modified, (await manager.GetEntryAsync(targetTree.Append("added")))?.LastWriteTime);
    }

    private async Task<MemoryFileManager> CreateManagerAsync()
    {
        var manager = new MemoryFileManager();
        await manager.CreateFolderAsync(source);
        await manager.CreateFolderAsync(target);
        return manager;
    }
}
