using System.IO;

namespace FourierTokens;

internal static class PairManifestPath
{
    internal static string GetFullPath(string path, string? baseDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (baseDirectory is not null && Path.IsPathRooted(path))
        {
            throw new InvalidDataException("'contourImage' must be relative to the manifest directory.");
        }

        // Windows device namespaces and alternate data streams are not ordinary corpus files.
        if (path.StartsWith(@"\\") || path.StartsWith("//") ||
            path.IndexOf(':', path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? 2 : 0) >= 0)
        {
            throw new InvalidDataException("Expected a local path without a device prefix or alternate data stream.");
        }

        string fullPath = baseDirectory is null ? Path.GetFullPath(path) : Path.GetFullPath(path, baseDirectory);
        if (fullPath.StartsWith(@"\\") || fullPath.StartsWith("//"))
        {
            throw new InvalidDataException("Expected a local path.");
        }

        if (baseDirectory is not null)
        {
            string relative = Path.GetRelativePath(baseDirectory, fullPath);
            if (relative == ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            {
                throw new InvalidDataException("'contourImage' must stay within the manifest directory.");
            }
        }

        return fullPath;
    }

    internal static void Validate(string fullPath, bool directory, bool allowMissing = false)
    {
        string? path = fullPath;
        while (path is not null)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            string deviceName = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
            if (deviceName is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$" ||
                deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) || deviceName.StartsWith("LPT", StringComparison.Ordinal)) &&
                "0123456789\u00B9\u00B2\u00B3".Contains(deviceName[3]))
            {
                throw new InvalidDataException($"'{path}' is a reserved device path.");
            }

            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 ||
                    attributes.HasFlag(FileAttributes.Directory) != directory)
                {
                    throw new InvalidDataException($"'{path}' must be a regular {(directory ? "directory" : "file")} without reparse points.");
                }
            }
            catch (IOException ex) when (allowMissing && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Output paths may be created after the entire input has been validated.
            }

            path = Path.GetDirectoryName(path);
            directory = true;
        }
    }
}
