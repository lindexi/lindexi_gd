using System.IO;

namespace VirtualFileExplorer.IntegrationTests;

internal static class IntegrationTestDirectory
{
    internal static string Create() => Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "VirtualFileExplorerTests", Guid.NewGuid().ToString("N"))).FullName;
}
