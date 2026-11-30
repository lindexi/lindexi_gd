using System.ComponentModel;
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace BackupCodeApp.Core;

/// <summary>Copies ordinary workspace files and records directory links, including nested links, in an XML manifest.</summary>
public sealed class WorkspaceBackup
{
    private const string FilesDirectoryName = "Files";
    private const string ManifestFileName = "Backup.xml";
    private const string LinkFileName = "Link.xml";

    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".coding-agent",
        "TestResults",
        "artifacts"
    };

    /// <summary>Writes the backup to a new directory, creating missing parent directories.</summary>
    public Task<BackupResult> CreateAsync(string sourcePath, string destinationPath,
        IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default) =>
        WriteAsync(sourcePath, destinationPath, copyFiles: true, progress, cancellationToken);

    /// <summary>Writes a standalone manifest without copying workspace contents, creating missing parent directories.</summary>
    public Task<BackupResult> ExportManifestAsync(string sourcePath, string manifestPath,
        IProgress<BackupProgress>? progress = null, CancellationToken cancellationToken = default) =>
        WriteAsync(sourcePath, manifestPath, copyFiles: false, progress, cancellationToken);

    private static async Task<BackupResult> WriteAsync(string sourcePath, string destinationPath, bool copyFiles,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        cancellationToken.ThrowIfCancellationRequested();

        var source = ResolveExistingDirectory(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath)));
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationPath));
        if (Path.Exists(destination) || Path.GetDirectoryName(destination) is not { } parent)
        {
            throw new IOException(Messages.Get("DestinationExists"));
        }

        parent = ResolveDestinationParent(parent);
        destination = Path.Combine(parent, Path.GetFileName(destination));
        var relativeDestination = Path.GetRelativePath(source, destination);
        if (!Path.IsPathRooted(relativeDestination) && relativeDestination != ".." &&
            !relativeDestination.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new IOException(Messages.Get("DestinationInsideSource"));
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".backup-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            var filesDirectory = copyFiles ? Directory.CreateDirectory(Path.Combine(staging, FilesDirectoryName)).FullName : null;
            var stagedManifest = Path.Combine(staging, ManifestFileName);
            var counts = new Counts();
            using (var manifest = XmlWriter.Create(stagedManifest, new XmlWriterSettings { Indent = true }))
            {
                manifest.WriteStartDocument();
                manifest.WriteStartElement("WorkspaceBackup");
                manifest.WriteAttributeString("Version", "1");
                manifest.WriteAttributeString("CreatedUtc", XmlConvert.ToString(DateTime.UtcNow, XmlDateTimeSerializationMode.Utc));
                if (copyFiles)
                {
                    manifest.WriteAttributeString("FilesDirectory", FilesDirectoryName);
                }
                else
                {
                    manifest.WriteAttributeString("ManifestOnly", "true");
                }

                var activeDirectories = new HashSet<string>(OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { source, staging };
                await ScanDirectoryAsync(new DirectoryInfo(source), filesDirectory, string.Empty, manifest, counts,
                    activeDirectories, progress, cancellationToken).ConfigureAwait(false);
                manifest.WriteEndElement();
                manifest.WriteEndDocument();
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (copyFiles)
            {
                Directory.Move(staging, destination);
                return new BackupResult(Path.Combine(destination, ManifestFileName), counts.Files, counts.Links, counts.Warnings);
            }

            File.Move(stagedManifest, destination);
            return new BackupResult(destination, 0, counts.Links, counts.Warnings);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch (IOException ex)
            {
                Trace.TraceWarning("{0}", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.TraceWarning("{0}", ex);
            }
        }
    }

    private static async Task ScanDirectoryAsync(DirectoryInfo directory, string? destination, string relativeDirectory,
        XmlWriter manifest, Counts counts, HashSet<string> activeDirectories, IProgress<BackupProgress>? progress,
        CancellationToken cancellationToken, bool linksOnly = false, Action? ensureParentWritten = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = linksOnly ? directory.GetFileSystemInfos() : directory.EnumerateFileSystemInfos();
        }
        catch (Exception ex) when (linksOnly && ex is (IOException or UnauthorizedAccessException))
        {
            ensureParentWritten?.Invoke();
            manifest.WriteElementString("Warning", ex.Message);
            counts.Warnings++;
            return;
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativePath = string.IsNullOrEmpty(relativeDirectory) ? entry.Name : $"{relativeDirectory}/{entry.Name}";
            var attributes = entry.Attributes;
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if (isDirectory && IgnoredDirectoryNames.Contains(entry.Name))
            {
                continue;
            }

            var isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
            var outputPath = destination is null ? null : Path.Combine(destination, entry.Name);
            XElement item;
            string? linkTarget = null;
            var includeTargetFiles = false;
            if (isReparsePoint)
            {
                if (isDirectory)
                {
                    (item, linkTarget, includeTargetFiles) = await DescribeLinkedDirectoryAsync(entry, relativePath, counts, activeDirectories,
                        cancellationToken).ConfigureAwait(false);
                }
                else if (linksOnly)
                {
                    continue;
                }
                else
                {
                    item = Entry("SkippedFile", relativePath);
                    item.SetAttributeValue("Reason", "ReparsePoint");
                    counts.Warnings++;
                }
            }
            else if (isDirectory)
            {
                if (!activeDirectories.Add(entry.FullName))
                {
                    continue;
                }

                if (!linksOnly && outputPath is not null)
                {
                    Directory.CreateDirectory(outputPath);
                }

                var directoryWritten = false;
                void EnsureDirectoryWritten()
                {
                    if (!directoryWritten)
                    {
                        ensureParentWritten?.Invoke();
                        manifest.WriteStartElement("Directory");
                        manifest.WriteAttributeString("Path", relativePath);
                        directoryWritten = true;
                    }
                }

                if (!linksOnly)
                {
                    EnsureDirectoryWritten();
                }

                try
                {
                    await ScanDirectoryAsync((DirectoryInfo)entry, outputPath, relativePath, manifest, counts,
                        activeDirectories, progress, cancellationToken, linksOnly, EnsureDirectoryWritten).ConfigureAwait(false);
                }
                finally
                {
                    activeDirectories.Remove(entry.FullName);
                }

                if (directoryWritten)
                {
                    manifest.WriteEndElement();
                }

                continue;
            }
            else if (linksOnly)
            {
                continue;
            }
            else
            {
                item = Entry("File", relativePath);
                if (outputPath is not null)
                {
                    await CopyFileAsync(entry, outputPath, cancellationToken).ConfigureAwait(false);
                    counts.Files++;
                }
            }

            ensureParentWritten?.Invoke();
            progress?.Report(new BackupProgress(relativePath, counts.Files, counts.Links, counts.Warnings));
            if (item.Name == "DirectoryLink" && outputPath is not null)
            {
                Directory.CreateDirectory(outputPath);
                using var stream = new FileStream(Path.Combine(outputPath, LinkFileName), FileMode.CreateNew, FileAccess.Write);
                item.Save(stream);
            }

            if (linkTarget is null)
            {
                item.WriteTo(manifest);
            }
            else
            {
                manifest.WriteStartElement(item.Name.LocalName);
                foreach (var attribute in item.Attributes())
                {
                    manifest.WriteAttributeString(attribute.Name.LocalName, attribute.Value);
                }

                foreach (var child in item.Elements())
                {
                    child.WriteTo(manifest);
                }

                var targetLinksOnly = linksOnly || !includeTargetFiles;
                activeDirectories.Add(linkTarget);
                try
                {
                    await ScanDirectoryAsync(new DirectoryInfo(linkTarget), outputPath, relativePath, manifest, counts,
                        activeDirectories, progress, cancellationToken, linksOnly: targetLinksOnly).ConfigureAwait(false);
                }
                finally
                {
                    activeDirectories.Remove(linkTarget);
                }

                manifest.WriteEndElement();
            }
        }
    }

    private static async Task CopyFileAsync(FileSystemInfo entry, string outputPath, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 81920, FileOptions.Asynchronous);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        File.SetLastWriteTimeUtc(output.SafeFileHandle, entry.LastWriteTimeUtc);
    }

    private static async Task<(XElement Item, string? Target, bool IncludeTargetFiles)> DescribeLinkedDirectoryAsync(FileSystemInfo entry,
        string relativePath, Counts counts, HashSet<string> activeDirectories, CancellationToken cancellationToken)
    {
        var item = Entry("DirectoryLink", relativePath);
        string? target = null;
        try
        {
            if (entry.LinkTarget is not { } linkTarget)
            {
                item.Name = "SkippedDirectory";
                throw new IOException(Messages.Get("UnsupportedDirectory"));
            }

            counts.Links++;
            item.SetAttributeValue("LinkTarget", linkTarget);
            target = Path.TrimEndingDirectorySeparator(DirectoryPath.Resolve(entry.FullName));
            if (!Directory.Exists(target))
            {
                var missingTarget = target;
                target = null;
                throw new DirectoryNotFoundException(string.Format(Messages.Get("DirectoryMissing"), missingTarget));
            }
            item.SetAttributeValue("ResolvedPath", target);
            if (activeDirectories.Contains(target))
            {
                item.SetAttributeValue("Status", "Cycle");
                AddWarning(item, counts, Messages.Get("DirectoryLinkCycle"));
                return (item, null, false);
            }

            var repository = await GitRepository.ReadAsync(target, cancellationToken).ConfigureAwait(false);
            if (repository is null)
            {
                item.SetAttributeValue("Status", "NotGitRepository");
                return (item, target, true);
            }

            item.SetAttributeValue("Status", "GitRepository");
            item.Add(new XElement("Git",
                new XAttribute("Root", repository.Root),
                new XAttribute("RelativePath", repository.RelativePath),
                repository.Commit is { } commit ? new XAttribute("Commit", commit) : null,
                repository.RemoteUrl is { } remoteUrl ? new XAttribute("OriginUrl", remoteUrl) : null));
            if (repository.Issue is { } issue)
            {
                AddWarning(item, counts, issue);
            }

            return (item, null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if (item.Name == "DirectoryLink")
            {
                var missing = target is null && (ex is DirectoryNotFoundException or Win32Exception { NativeErrorCode: 2 or 3 });
                item.SetAttributeValue("Status", missing ? "Missing" : "Unresolved");
            }

            AddWarning(item, counts, ex.Message);
        }

        return (item, target, false);
    }

    private static void AddWarning(XElement item, Counts counts, string message)
    {
        item.Add(new XElement("Warning", message));
        counts.Warnings++;
    }

    private static string ResolveDestinationParent(string path)
    {
        var missingSegments = new Stack<string>();
        while (!Path.Exists(path) && Path.GetDirectoryName(path) is { } parent)
        {
            missingSegments.Push(Path.GetFileName(path));
            path = parent;
        }

        var resolved = ResolveExistingDirectory(path);
        foreach (var segment in missingSegments)
        {
            resolved = Path.Combine(resolved, segment);
        }

        return resolved;
    }

    private static string ResolveExistingDirectory(string path) => Directory.Exists(path)
        ? DirectoryPath.Resolve(path)
        : throw new DirectoryNotFoundException(string.Format(Messages.Get("DirectoryMissing"), path));

    private static XElement Entry(string kind, string relativePath) => new(kind, new XAttribute("Path", relativePath));

    private sealed class Counts
    {
        internal int Files;
        internal int Links;
        internal int Warnings;
    }
}

/// <summary>Reports the last processed entry and the running totals.</summary>
public sealed record BackupProgress(string RelativePath, int FilesCopied, int DirectoryLinks, int Warnings);

/// <summary>Identifies the completed backup manifest and its entry totals.</summary>
public sealed record BackupResult(string ManifestPath, int FilesCopied, int DirectoryLinks, int Warnings);
