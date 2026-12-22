using FolderSync.Core;
using VirtualFileExplorer.Core;
using VirtualFileExplorer.Core.PhysicalFileManagers;

namespace FolderSync;

internal static class LocalSync
{
    private static readonly VirtualPath Source = VirtualPath.Root.Append("Source");
    private static readonly VirtualPath Target = VirtualPath.Root.Append("Target");

    internal static Task<SyncPlan> CompareAsync(SyncConfiguration configuration, CancellationToken token) =>
        Task.Run(() =>
        {
            var manager = new PhysicalFileManager(new Dictionary<string, string>
            {
                [Source.Name!] = configuration.Source,
                [Target.Name!] = configuration.Target
            });
            return SyncPlan.CompareAsync(manager, Source, Target, configuration.Rules, configuration.CompareContent, token);
        }, token);
}
