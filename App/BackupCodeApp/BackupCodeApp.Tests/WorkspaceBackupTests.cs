using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using BackupCodeApp.Core;
using Xunit;

namespace BackupCodeApp.Tests;

public sealed class WorkspaceBackupTests
{
    [Fact]
    public async Task WhenSourceContainsARegularFileThenItsContentsAreCopiedAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(source, "nested")).FullName, "sample.txt");
        const string contents = "sample contents";
        await File.WriteAllTextAsync(file, contents);

        await new WorkspaceBackup().CreateAsync(source, destination);

        Assert.Equal(contents, await File.ReadAllTextAsync(Path.Combine(root, "result", "Files", "nested", "sample.txt")));
    }

    [Fact]
    public async Task WhenSourceContainsARegularFileThenManifestRecordsItsRelativePathAsync()
    {
        var (_, source, destination) = CreateWorkspace();
        var nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        await File.WriteAllTextAsync(Path.Combine(nested, "a&b.txt"), "content");

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        Assert.Equal("nested/a&b.txt", XDocument.Load(result.ManifestPath).Root?.Element("Directory")?.Element("File")?.Attribute("Path")?.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenWorkspaceContainsIgnoredDirectoriesThenTheyAreOmittedAsync(bool exportOnly)
    {
        var (_, source, destination) = CreateWorkspace();
        var nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        Directory.CreateDirectory(Path.Combine(source, ".coding-agent"));
        Directory.CreateDirectory(Path.Combine(nested, "testresults"));
        Directory.CreateDirectory(Path.Combine(nested, "artifacts"));
        await File.WriteAllTextAsync(Path.Combine(nested, "artifacts", "ignored.txt"), "ignored");
        await File.WriteAllTextAsync(Path.Combine(source, "artifacts"), "regular file");
        var backup = new WorkspaceBackup();

        var result = await (exportOnly ? backup.ExportManifestAsync(source, destination + ".xml")
            : backup.CreateAsync(source, destination));

        var entries = XDocument.Load(result.ManifestPath).Descendants()
            .Select(element => (string?)element.Attribute("Path")).Where(path => path is not null)
            .Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "artifacts", "nested" }, entries);
        Assert.False(Directory.Exists(Path.Combine(destination, "Files", ".coding-agent")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Files", "nested", "testresults")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Files", "nested", "artifacts")));
    }

    [Fact]
    public async Task WhenExportingManifestThenOnlyTheXmlFileIsPublishedAsync()
    {
        var (root, source, _) = CreateWorkspace();
        var target = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var manifest = Path.Combine(target, "manifest.xml");
        var nested = Directory.CreateDirectory(Path.Combine(source, "nested")).FullName;
        using var lockedFile = File.Open(Path.Combine(nested, "sample.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

        await new WorkspaceBackup().ExportManifestAsync(source, manifest);

        Assert.Equal(new[] { manifest }, Directory.GetFileSystemEntries(target));
        var xml = XDocument.Load(manifest).Root;
        Assert.Equal("WorkspaceBackup", xml?.Name.LocalName);
        Assert.Equal("1", (string?)xml?.Attribute("Version"));
        Assert.Equal("true", (string?)xml?.Attribute("ManifestOnly"));
        Assert.Null(xml?.Attribute("FilesDirectory"));
        Assert.Equal("nested/sample.txt", (string?)xml?.Element("Directory")?.Element("File")?.Attribute("Path"));
    }

    [Fact]
    public async Task WhenExportingAGitDirectoryLinkThenTheCommitIsRecordedAsync()
    {
        var (root, source, _) = CreateWorkspace();
        var repository = Path.Combine(root, "repository");
        var commit = CreateRepository(repository);
        Directory.CreateSymbolicLink(Path.Combine(source, "dependency"), repository);
        var manifest = Path.Combine(root, "manifest.xml");

        await new WorkspaceBackup().ExportManifestAsync(source, manifest);

        Assert.Equal(commit, XDocument.Load(manifest).Root?.Element("DirectoryLink")?.Element("Git")?.Attribute("Commit")?.Value);
    }

    [Fact]
    public async Task WhenManifestExportIsCanceledThenNoXmlIsPublishedAsync()
    {
        var (root, source, _) = CreateWorkspace();
        var manifest = Path.Combine(root, "manifest.xml");
        await File.WriteAllTextAsync(Path.Combine(source, "sample.txt"), "content");
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WorkspaceBackup().ExportManifestAsync(source,
            manifest, new CancelOnProgress(cancellation), cancellation.Token));

        Assert.False(File.Exists(manifest));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenSaveDirectoryIsMissingThenItIsCreatedAsync(bool exportOnly)
    {
        var (root, source, _) = CreateWorkspace();
        var parent = Path.Combine(root, "output", "nested");
        var destination = Path.Combine(parent, exportOnly ? "result.xml" : "result");
        var expectedManifest = exportOnly ? destination : Path.Combine(destination, "Backup.xml");
        var backup = new WorkspaceBackup();

        await (exportOnly ? backup.ExportManifestAsync(source, destination) : backup.CreateAsync(source, destination));

        Assert.True(File.Exists(expectedManifest));
    }

    [Fact]
    public async Task WhenMissingDestinationParentResolvesInsideSourceThenItIsNotCreatedAsync()
    {
        var (root, source, _) = CreateWorkspace();
        var alias = Directory.CreateSymbolicLink(Path.Combine(root, "alias"), source).FullName;
        var destination = Path.Combine(alias, "missing", "result");

        await Assert.ThrowsAsync<IOException>(() => new WorkspaceBackup().CreateAsync(source, destination));

        Assert.False(Directory.Exists(Path.Combine(source, "missing")));
    }

    [Fact]
    public async Task WhenDestinationIsInsideSourceThenBackupIsRejectedAsync()
    {
        var (_, source, _) = CreateWorkspace();

        await Assert.ThrowsAsync<IOException>(() => new WorkspaceBackup().CreateAsync(source, Path.Combine(source, "result")));
    }

    [Fact]
    public async Task WhenDestinationParentLinksIntoSourceThenBackupIsRejectedAsync()
    {
        var (root, source, _) = CreateWorkspace();
        var alias = Directory.CreateSymbolicLink(Path.Combine(root, "alias"), source).FullName;

        await Assert.ThrowsAsync<IOException>(() => new WorkspaceBackup().CreateAsync(source, Path.Combine(alias, "result")));
    }

    [Fact]
    public async Task WhenCanceledWhileCopyingThenNoBackupIsPublishedAsync()
    {
        var (_, source, destination) = CreateWorkspace();
        await File.WriteAllTextAsync(Path.Combine(source, "sample.txt"), "content");
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WorkspaceBackup().CreateAsync(source, destination,
            new CancelOnProgress(cancellation), cancellation.Token));
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public async Task WhenLinkTargetsGitSubdirectoryThenManifestRecordsRepositoryCoordinatesAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var repository = Path.Combine(root, "repository");
        var commit = CreateRepository(repository);
        var target = Directory.CreateDirectory(Path.Combine(repository, "module with spaces")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(source, "dependency"), target);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        var git = XDocument.Load(Path.Combine(destination, "Files", "dependency", "Link.xml")).Root?.Element("Git");
        Assert.Equal((repository, commit, "module with spaces", "https://example.invalid/sample.git"),
            (git?.Attribute("Root")?.Value?.Replace('/', Path.DirectorySeparatorChar), git?.Attribute("Commit")?.Value,
                git?.Attribute("RelativePath")?.Value, git?.Attribute("OriginUrl")?.Value));
    }

    [Fact]
    public async Task WhenDirectoryLinkHasNoRepositoryThenItsRegularFileIsCopiedAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "sample.txt"), "content");
        Directory.CreateSymbolicLink(Path.Combine(source, "dependency"), target);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(destination, "Files", "dependency", "sample.txt")));
        Assert.Equal(1, result.FilesCopied);
    }

    [Fact]
    public async Task WhenSourceContainsAFileLinkThenOnlyASkippedEntryIsRecordedAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var target = Path.Combine(root, "target.txt");
        await File.WriteAllTextAsync(target, "content");
        File.CreateSymbolicLink(Path.Combine(source, "alias.txt"), target);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        Assert.Equal("alias.txt", XDocument.Load(result.ManifestPath).Root?.Element("SkippedFile")?.Attribute("Path")?.Value);
    }

    [Fact]
    public async Task WhenDirectoryLinkIsBrokenThenItsManifestEntryHasAWarningAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(source, "dependency"), target);
        Directory.Delete(target);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        Assert.NotNull(XDocument.Load(result.ManifestPath).Root?.Element("DirectoryLink")?.Element("Warning"));
        var link = XDocument.Load(Path.Combine(destination, "Files", "dependency", "Link.xml")).Root;
        Assert.Equal("Missing", (string?)link?.Attribute("Status"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenLinkTargetsAContainerThenNestedRepositoryLinksAreRecordedAsync(bool exportOnly)
    {
        var (root, source, destination) = CreateWorkspace();
        var group = Directory.CreateDirectory(Path.Combine(root, "container", "group")).FullName;
        var repository = Path.Combine(root, "repository");
        var commit = CreateRepository(repository);
        await File.WriteAllTextAsync(Path.Combine(group, "sample.txt"), "content");
        await File.WriteAllTextAsync(Path.Combine(repository, "repository-file.txt"), "content");
        Directory.CreateSymbolicLink(Path.Combine(repository, "back"), source);
        Directory.CreateSymbolicLink(Path.Combine(group, "dependency"), repository);
        Directory.CreateSymbolicLink(Path.Combine(source, "outer"), Path.GetDirectoryName(group)!);
        var backup = new WorkspaceBackup();

        var result = await (exportOnly ? backup.ExportManifestAsync(source, destination + ".xml")
            : backup.CreateAsync(source, destination));

        var manifest = XDocument.Load(result.ManifestPath).Root!;
        var outer = Assert.Single(manifest.Elements("DirectoryLink"));
        var groupNode = Assert.Single(outer.Elements("Directory"));
        var nested = Assert.Single(groupNode.Elements("DirectoryLink"));
        Assert.Equal("outer/group/dependency", (string?)nested.Attribute("Path"));
        Assert.Equal(commit, (string?)nested.Element("Git")?.Attribute("Commit"));
        Assert.Equal("outer/group/sample.txt", (string?)Assert.Single(manifest.Descendants("File")).Attribute("Path"));
        Assert.Equal(!exportOnly, File.Exists(Path.Combine(destination, "Files", "outer", "group", "sample.txt")));
        var linkDirectory = Path.Combine(destination, "Files", "outer", "group", "dependency");
        Assert.Equal(!exportOnly, File.Exists(Path.Combine(linkDirectory, "Link.xml")));
        Assert.False(File.Exists(Path.Combine(linkDirectory, "repository-file.txt")));
        Assert.Equal(".", (string?)nested.Element("Git")?.Attribute("RelativePath"));
        Assert.Empty(nested.Descendants("DirectoryLink"));
    }

    [Fact]
    public async Task WhenNestedLinkPointsBackToSourceThenTheScanStopsAtThatLinkAsync()
    {
        var (root, source, destination) = CreateWorkspace();
        var target = Directory.CreateDirectory(Path.Combine(root, "container")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(target, "back"), source);
        Directory.CreateSymbolicLink(Path.Combine(source, "outer"), target);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        var outer = Assert.Single(XDocument.Load(result.ManifestPath).Root!.Elements("DirectoryLink"));
        var back = Assert.Single(outer.Elements("DirectoryLink"));
        Assert.Equal("outer/back", (string?)back.Attribute("Path"));
        Assert.NotNull(back.Element("Warning"));
        Assert.Empty(back.Elements("DirectoryLink"));
    }

    [Fact]
    public async Task WhenLinkTargetsReferenceDirectoryThenManifestRecordsNestedLinksAsync()
    {
        var (_, source, destination) = CreateWorkspace();
        var reference = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Reference"));
        var sample = new DirectoryInfo(reference).EnumerateDirectories()
            .Where(directory => Directory.Exists(directory.FullName))
            .Select(directory => (Directory: directory, Links: directory.EnumerateDirectories()
                .Where(child => child.LinkTarget is not null).Select(child => child.Name).ToArray(),
                File: directory.EnumerateFiles().FirstOrDefault(file => (file.Attributes & FileAttributes.ReparsePoint) == 0)))
            .First(candidate => candidate.Links.Length > 0 && candidate.File is not null);
        Directory.CreateSymbolicLink(Path.Combine(source, "reference-link"), sample.Directory.FullName);
        var expected = sample.Links.Select(name => $"reference-link/{name}").Order(StringComparer.Ordinal);

        var result = await new WorkspaceBackup().CreateAsync(source, destination);

        var outer = Assert.Single(XDocument.Load(result.ManifestPath).Root!.Elements("DirectoryLink"));
        var actual = outer.Elements("DirectoryLink").Select(link => (string?)link.Attribute("Path"))
            .Order(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(actual), "The manifest did not record all direct child links of the reference sample.");
        var sampleFile = sample.File!;
        var copied = Path.Combine(destination, "Files", "reference-link", sampleFile.Name);
        Assert.Equal(await File.ReadAllBytesAsync(sampleFile.FullName), await File.ReadAllBytesAsync(copied));
    }

    private static (string Root, string Source, string Destination) CreateWorkspace()
    {
        var root = Path.Combine(Path.GetTempPath(), $"workspace-backup-tests-{Guid.NewGuid():N}");
        return (root, Directory.CreateDirectory(Path.Combine(root, "source")).FullName, Path.Combine(root, "result"));
    }

    private static string CreateRepository(string repository)
    {
        var git = Path.Combine(repository, ".git");
        Directory.CreateDirectory(Path.Combine(git, "refs", "heads"));
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(git, "config"), "[remote \"origin\"]\n\turl = https://example.invalid/sample.git\n");
        var tree = WriteGitObject(git, "tree", "");
        var commit = WriteGitObject(git, "commit", $"tree {tree}\nauthor Test <test@example.invalid> 1700000000 +0000\n"
            + "committer Test <test@example.invalid> 1700000000 +0000\n\nSample commit\n");
        File.WriteAllText(Path.Combine(git, "refs", "heads", "main"), commit + "\n");
        return commit;
    }

    private static string WriteGitObject(string git, string type, string contents)
    {
        var bytes = Encoding.UTF8.GetBytes($"{type} {Encoding.UTF8.GetByteCount(contents)}\0{contents}");
        var hash = Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();
        var directory = Directory.CreateDirectory(Path.Combine(git, "objects", hash[..2])).FullName;
        using var file = File.Create(Path.Combine(directory, hash[2..]));
        using var compressed = new ZLibStream(file, CompressionLevel.Optimal);
        compressed.Write(bytes);
        return hash;
    }

    private sealed class CancelOnProgress(CancellationTokenSource cancellation) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => cancellation.Cancel();
    }
}
