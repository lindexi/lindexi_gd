using VirtualFileExplorer.Core;
using VirtualFileExplorer.Core.PhysicalFileManagers;
using Xunit;

namespace FolderSync.Core.Tests;

public class SyncPlanTests
{
    private readonly string left = Directory.CreateTempSubdirectory().FullName;
    private readonly string right = Directory.CreateTempSubdirectory().FullName;

    private Task<SyncPlan> CompareAsync(string rules = "", bool content = false) => CompareRootsAsync(left, right, rules, content);

    private static async Task<SyncPlan> CompareRootsAsync(string source, string target, string rules = "", bool content = false)
    {
        var manager = new PhysicalFileManager(new Dictionary<string, string> { ["source"] = source, ["target"] = target });
        return await SyncPlan.CompareAsync(manager, VirtualPath.Root.Append("source"), VirtualPath.Root.Append("target"), rules, content, CancellationToken.None);
    }

    [Fact]
    public async Task SelectedLinkedRootSupportsCopyAndDeletion()
    {
        var alias = Directory.CreateSymbolicLink(Path.Combine(Directory.CreateTempSubdirectory().FullName, "Code"), right);
        File.WriteAllText(Path.Combine(right, "old"), "old");
        File.WriteAllText(Path.Combine(left, "new"), "new");
        var plan = await CompareRootsAsync(left, alias.FullName + Path.DirectorySeparatorChar);
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(["new"], new DirectoryInfo(right).GetFiles().Select(file => file.Name));
    }

    [Fact]
    public async Task LinkedAncestorCannotHideOverlappingRoots()
    {
        var alias = Directory.CreateSymbolicLink(Path.Combine(Directory.CreateTempSubdirectory().FullName, "alias"), left);
        var nested = Directory.CreateDirectory(Path.Combine(alias.FullName, "nested"));
        var error = await Assert.ThrowsAsync<IOException>(() => CompareRootsAsync(left, nested.FullName));
        Assert.Contains("相互包含", error.Message);
    }

    [Fact]
    public async Task EqualSubtreeIsSelectableWithoutWriting()
    {
        var a = Directory.CreateDirectory(Path.Combine(left, "docs"));
        var b = Directory.CreateDirectory(Path.Combine(right, "docs"));
        File.WriteAllText(Path.Combine(a.FullName, "same"), "same");
        File.Copy(Path.Combine(a.FullName, "same"), Path.Combine(b.FullName, "same"));
        b.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-5);
        var before = b.LastWriteTimeUtc;
        var plan = await CompareAsync();
        Assert.Equal(Change.Equal, plan.Items.Single().Action);
        plan.Selection.Selected = false;
        Assert.False(plan.Items[0].Children[0].Selected);
        plan.Selection.Selected = true;
        Assert.True(plan.Items[0].Children[0].Selected);
        Assert.Equal((0, 0), plan.CountSelected());
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(before, Directory.GetLastWriteTimeUtc(b.FullName));
    }

    [Fact]
    public async Task FilterScopesSelectionAndExecutionToMatchingDescendants()
    {
        var a = Directory.CreateDirectory(Path.Combine(left, "docs"));
        var b = Directory.CreateDirectory(Path.Combine(right, "docs"));
        File.WriteAllText(Path.Combine(a.FullName, "new"), "new");
        File.WriteAllText(Path.Combine(a.FullName, "update"), "updated");
        File.WriteAllText(Path.Combine(b.FullName, "update"), "old");
        File.WriteAllText(Path.Combine(b.FullName, "delete"), "old");
        var plan = await CompareAsync();
        var folder = plan.Items.Single();
        Assert.Equal(Change.Mixed, folder.Action);
        folder.Children.Single(i => i.Action == Change.Replace).Selected = false;
        Assert.Null(plan.Selection.Selected);
        plan.Filter(new HashSet<Change> { Change.Delete, Change.Replace });
        Assert.True(plan.Selection.Selected);
        Assert.Equal("new", folder.VisibleChildren.Single().Name);
        plan.Selection.Selected = false;
        Assert.Equal((0, 0), plan.CountSelected());
        plan.Selection.Selected = true;
        await plan.ApplyAsync(CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(b.FullName, "delete")));
        plan.Filter(new HashSet<Change>());
        Assert.Null(plan.Selection.Selected);
        Assert.Equal((0, 1), plan.CountSelected());
    }

    [Fact]
    public async Task PartialCopyKeepsUncheckedItemsForNextSync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(left, "docs"));
        File.WriteAllText(Path.Combine(folder.FullName, "a"), "one");
        File.WriteAllText(Path.Combine(folder.FullName, "b"), "two");
        var plan = await CompareAsync();
        var docs = plan.Items.Single();
        docs.Children[1].Selected = false;
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(Change.Mixed, docs.Action);
        Assert.Equal(Change.Equal, docs.Children[0].Action);
        Assert.False(docs.Children[1].Selected);
        docs.Selected = true;
        Assert.Equal((1, 0), plan.CountSelected());
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(Change.Equal, docs.Action);
    }

    [Fact]
    public async Task FilterHidesCompletedItemsWithoutRemovingThemFromPlan()
    {
        File.WriteAllText(Path.Combine(left, "file"), "new");
        var plan = await CompareAsync();
        plan.Filter(new HashSet<Change> { Change.Equal });
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Empty(plan.Selection.VisibleChildren);
        plan.Filter(new HashSet<Change>());
        Assert.Equal(Change.Equal, plan.Selection.VisibleChildren.Single().Action);
    }

    [Fact]
    public async Task PartialDeletionKeepsUncheckedChildAndParent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(right, "folder"));
        File.WriteAllText(Path.Combine(folder.FullName, "keep"), "a");
        File.WriteAllText(Path.Combine(folder.FullName, "remove"), "b");
        var plan = await CompareAsync();
        plan.Items.Single().Children[0].Selected = false;
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(["keep"], folder.GetFiles().Select(f => f.Name));
    }

    [Fact]
    public async Task FolderToggleCascadesToAllDescendants()
    {
        Directory.CreateDirectory(Path.Combine(left, "a", "b", "c"));
        var plan = await CompareAsync();
        plan.Items.Single().Selected = false;
        Assert.False(plan.Items[0].Children[0].Children[0].Selected);
    }

    [Fact]
    public async Task CheckedRightOnlyFolderIsDeletedBottomUp()
    {
        Directory.CreateDirectory(Path.Combine(right, "a", "b", "c"));
        var plan = await CompareAsync();
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Empty(Directory.GetDirectories(right));
    }

    [Theory]
    [InlineData("xx")]
    [InlineData(@"a\xx")]
    public async Task WildcardProtectsIgnoredSubtree(string relative)
    {
        var folder = Directory.CreateDirectory(Path.Combine(right, relative));
        var file = Path.Combine(folder.FullName, "keep");
        File.WriteAllText(file, "saved");
        var plan = await CompareAsync(@"*\xx\*");
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal("saved", File.ReadAllText(file));
    }

    [Theory]
    [InlineData(true, "new")]
    [InlineData(false, "old")]
    public async Task ContentComparisonDetectsEqualLengthChanges(bool content, string expected)
    {
        var target = Path.Combine(right, "data");
        var source = Path.Combine(left, "data");
        File.WriteAllText(target, "old");
        File.WriteAllText(source, "new");
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
        var plan = await CompareAsync(content: content);
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(expected, File.ReadAllText(target));
    }

    [Fact]
    public async Task CopyPreservesModificationTime()
    {
        var source = Path.Combine(left, "data");
        File.WriteAllText(source, "new");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-10));
        var plan = await CompareAsync();
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(File.GetLastWriteTimeUtc(source), File.GetLastWriteTimeUtc(Path.Combine(right, "data")));
    }

    [Fact]
    public async Task NewlyAppearedSourcePreventsDeletion()
    {
        File.WriteAllText(Path.Combine(right, "data"), "old");
        var plan = await CompareAsync();
        File.WriteAllText(Path.Combine(left, "data"), "new");
        await Assert.ThrowsAsync<IOException>(() => plan.ApplyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ExistingFolderTimeIsRestoredAfterCopy()
    {
        var source = Directory.CreateDirectory(Path.Combine(left, "folder"));
        var target = Directory.CreateDirectory(Path.Combine(right, "folder"));
        File.WriteAllText(Path.Combine(source.FullName, "file"), "data");
        source.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);
        var plan = await CompareAsync();
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal(source.LastWriteTimeUtc, target.LastWriteTimeUtc);
    }

    [Fact]
    public async Task ProgressCountsOnlySelectedItemsInExecutionOrder()
    {
        File.WriteAllText(Path.Combine(left, "new"), "abc");
        File.WriteAllText(Path.Combine(right, "old"), "old");
        File.WriteAllText(Path.Combine(right, "keep"), "keep");
        var plan = await CompareAsync();
        plan.Items.Single(item => item.Name == "keep").Selected = false;
        List<SyncProgress> updates = [];
        await plan.ApplyAsync(CancellationToken.None, updates.Add);
        Assert.Equal(new SyncProgress[]
        {
            new(SyncStage.Verify, VirtualPath.Parse("new"), 0, 2),
            new(SyncStage.Verify, VirtualPath.Parse("old"), 1, 2),
            new(SyncStage.Copy, VirtualPath.Parse("new"), 0, 2, 0, 3),
            new(SyncStage.Copy, VirtualPath.Parse("new"), 0, 2, 3, 3),
            new(SyncStage.Delete, VirtualPath.Parse("old"), 1, 2),
            new(SyncStage.Completed, VirtualPath.RelativeRoot, 2, 2)
        }, updates);
    }

    [Fact]
    public async Task CancellingDuringCopyPreservesOriginalFile()
    {
        var original = Path.Combine(right, "file");
        File.WriteAllText(original, "original");
        File.WriteAllBytes(Path.Combine(left, "file"), new byte[131072]);
        var plan = await CompareAsync();
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => plan.ApplyAsync(cancellation.Token, progress =>
        {
            if (progress.BytesCopied > 0 && progress.BytesCopied < progress.FileSize) cancellation.Cancel();
        }));
        Assert.Equal("original", File.ReadAllText(original));
    }

    [Fact]
    public async Task NestedRootsAreRejected()
    {
        var nested = Directory.CreateDirectory(Path.Combine(left, "nested"));
        await Assert.ThrowsAsync<IOException>(() => CompareRootsAsync(left, nested.FullName));
    }

    [Fact]
    public async Task TypeConflictLeavesExistingFileUntouched()
    {
        var file = Path.Combine(right, "data");
        File.WriteAllText(file, "old");
        Directory.CreateDirectory(Path.Combine(left, "data"));
        var plan = await CompareAsync();
        await plan.ApplyAsync(CancellationToken.None);
        Assert.Equal("old", File.ReadAllText(file));
    }
}
