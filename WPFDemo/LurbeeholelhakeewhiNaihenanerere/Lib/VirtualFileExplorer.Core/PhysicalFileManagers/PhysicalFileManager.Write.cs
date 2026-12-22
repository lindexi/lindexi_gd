namespace VirtualFileExplorer.Core.PhysicalFileManagers;

public sealed partial class PhysicalFileManager
{
    /// <inheritdoc />
    public override async Task<VirtualFileInfo> WriteFileAsync(VirtualPath path, Stream content, VirtualFileSystemEntry? expected,
        bool overwrite, DateTimeOffset? created, DateTimeOffset? modified, Func<CancellationToken, Task>? beforeCommit,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (overwrite ? expected is not VirtualFileInfo : expected is not null)
            throw new ArgumentException(Messages.Get("ExpectedFile"), nameof(expected));

        var stage = await Task.Run(() =>
        {
            var target = FindTarget(path, token);
            CheckWriteTarget(target, expected);
            return FindStage(target, token);
        }, token).ConfigureAwait(false);

        var createdStage = false;
        var committed = false;
        try
        {
            token.ThrowIfCancellationRequested();
            await using (var output = CreateStageFile(stage.PhysicalPath))
            {
                createdStage = true;
                await content.CopyToAsync(output, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }

            var stagedFile = RequireStageFile(stage, token);
            SetTimes(stagedFile, created, modified);
            var stagedSnapshot = (VirtualFileInfo)Snapshot(stage with { Info = stagedFile });
            if (beforeCommit is not null)
                await beforeCommit(token).ConfigureAwait(false);

            var target = VerifyStageParent(path, stage, token);
            CheckWriteTarget(target, expected);
            VerifyExpected(stage with { Info = RequireStageFile(stage, token) }, stagedSnapshot);
            token.ThrowIfCancellationRequested();
            PhysicalOperations.Move(stage.PhysicalPath, target.PhysicalPath, overwrite);
            committed = true;
            return new VirtualFileInfo(target.Path, stagedSnapshot.Length)
            {
                CreatedTime = stagedSnapshot.CreatedTime,
                LastWriteTime = stagedSnapshot.LastWriteTime,
                LastAccessTime = stagedSnapshot.LastAccessTime
            };
        }
        finally
        {
            if (createdStage && !committed)
                CleanupStage(stage, directory: false);
        }
    }

    private void CheckWriteTarget(Location target, VirtualFileSystemEntry? expected)
    {
        RejectLink(target);
        if (expected is null)
            RequireAbsent(target);
        else
            VerifyExpected(target, expected);
    }

    private Location FindStage(Location target, CancellationToken token)
    {
        var parent = target.Path.Parent.GetValueOrDefault();
        while (true)
        {
            var stage = FindTarget(parent.Append(Path.GetRandomFileName()), token);
            if (stage.Info is null && !NameComparer.Equals(target.PhysicalPath, stage.PhysicalPath))
                return stage;
        }
    }

    private Location VerifyStageParent(VirtualPath path, Location stage, CancellationToken token)
    {
        var target = FindTarget(path, token);
        if (!NameComparer.Equals(Path.GetDirectoryName(stage.PhysicalPath), Path.GetDirectoryName(target.PhysicalPath)))
            throw new IOException(Messages.Format("Changed", path));
        return target;
    }

    private FileInfo RequireStageFile(Location stage, CancellationToken token)
    {
        var current = RequireMutableEntry(stage.Path, token);
        if (!NameComparer.Equals(current.PhysicalPath, stage.PhysicalPath) || current.Info is not FileInfo file)
            throw new IOException(Messages.Format("Changed", stage.Path));
        return file;
    }

    private static FileStream CreateStageFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private async Task CopyDirectoryAsync(Location source, VirtualPath stagingPath, CancellationToken token)
    {
        var directory = RequireMutableEntry(source.Path, token);
        if (directory.Info is not DirectoryInfo || !NameComparer.Equals(source.PhysicalPath, directory.PhysicalPath))
            throw new IOException(Messages.Format("Changed", source.Path));
        var snapshot = Snapshot(directory);
        foreach (var child in ReadChildren(directory, token))
        {
            var current = RequireMutableEntry(child.Path, token);
            var target = FindTarget(stagingPath.Append(current.Path.Name!), token);
            RequireAbsent(target);
            if (current.Info is DirectoryInfo)
            {
                PhysicalOperations.CreateDirectory(target.PhysicalPath);
                await CopyDirectoryAsync(current, target.Path, token).ConfigureAwait(false);
            }
            else
            {
                var file = Snapshot(current);
                await using (var input = OpenRead(current))
                await using (var output = CreateStageFile(target.PhysicalPath))
                    await input.CopyToAsync(output, token).ConfigureAwait(false);

                VerifyExpected(RequireMutableEntry(current.Path, token), file);
                SetTimes(RequireStageFile(target, token), file.CreatedTime, file.LastWriteTime);
            }
        }

        VerifyExpected(RequireMutableEntry(directory.Path, token), snapshot);
        var staged = RequireDirectory(stagingPath, token);
        SetTimes(staged.Info!, snapshot.CreatedTime, snapshot.LastWriteTime);
    }

    private void CleanupStage(Location stage, bool directory)
    {
        try
        {
            var parent = Path.GetDirectoryName(stage.PhysicalPath)!;
            if (!NameComparer.Equals(ResolveDirectory(parent), parent))
                throw new IOException(Messages.Format("Changed", stage.Path));
            if (directory)
                Directory.Delete(stage.PhysicalPath, recursive: true);
            else
                File.Delete(stage.PhysicalPath);
        }
        catch (IOException error)
        {
            throw new IOException(Messages.Format("CleanupFailed", stage.Path), error);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new IOException(Messages.Format("CleanupFailed", stage.Path), error);
        }
    }
}
