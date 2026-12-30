namespace XiaoXiIme.RuntimeBuilder;

internal static class SdkAssembly
{
    internal static async Task AssembleAsync(string runtime, string compiler, string builder, string destination,
        DotNetRelease release, HttpClient client, CancellationToken token)
    {
        string Native(string arch) => Path.Combine(runtime, "artifacts", "bin", "coreclr", $"windows.{arch}.Release", "xiaoxiime");
        string Pack(string arch) => Path.Combine(destination, "packs", $"XiaoXiIme.NativeAOT.win-{arch}", release.Runtime);

        var tools = Path.Combine(Pack("x64"), "tools");
        foreach (var file in Directory.EnumerateFiles(compiler))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("clrjit_universal", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("clrjit_unix", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("clrjit_win_x64_x64.dll", StringComparison.OrdinalIgnoreCase))
                continue;

            Copy(file, tools);
        }

        Copy(Path.Combine(Native("x64"), "clrjit.dll"), tools);
        foreach (var pdb in new[] { "clrjit.pdb", "clrjit_win_x86_x64.pdb", "jitinterface_x64.pdb" })
            CopySymbol(Path.Combine(Native("x64"), "PDB", pdb), tools);

        foreach (var arch in new[] { "x64", "x86" })
        {
            var native = Path.Combine(Pack(arch), "native");
            Copy(Path.Combine(Native(arch), "aotsdk", "Runtime.WorkstationGC.lib"), native);
            CopySymbol(Path.Combine(Native(arch), "aotsdk", "Runtime.WorkstationGC.pdb"), native);
        }

        var licenses = Path.Combine(destination, "licenses", "dotnet-runtime");
        Copy(Path.Combine(runtime, "LICENSE.TXT"), licenses);
        Copy(Path.Combine(runtime, "THIRD-PARTY-NOTICES.TXT"), licenses);

        await DownloadPackagesAsync(client, release.Runtime, Path.Combine(destination, "offline-feed"), token);

        async Task RenderAsync(string name, string directory)
        {
            var template = await File.ReadAllTextAsync(Path.Combine(builder, name), token);
            var content = template.Replace("@SDK@", release.Sdk)
                .Replace("@RUNTIME@", release.Runtime)
                .Replace("@FRAMEWORK@", Version.Parse(release.Runtime).ToString(2));
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, name), content, token);
        }

        await RenderAsync("XiaoXiIme.NativeAot.targets",
            Path.Combine(destination, "sdk", release.Sdk, "Current", "Microsoft.Common.targets", "ImportAfter"));
        await RenderAsync("DISTRIBUTION.txt", destination);
    }

    private static async Task DownloadPackagesAsync(HttpClient client, string version, string feed, CancellationToken token)
    {
        Directory.CreateDirectory(feed);
        string[] packages =
        [
            "microsoft.dotnet.ilcompiler", "runtime.win-x64.microsoft.dotnet.ilcompiler", "microsoft.net.illink.tasks",
            "microsoft.netcore.app.runtime.nativeaot.win-x64", "microsoft.netcore.app.runtime.nativeaot.win-x86",
            "microsoft.netcore.app.runtime.win-x64", "microsoft.netcore.app.runtime.win-x86",
            "microsoft.aspnetcore.app.runtime.win-x64", "microsoft.aspnetcore.app.runtime.win-x86",
            "microsoft.windowsdesktop.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x86"
        ];
        foreach (var package in packages)
        {
            var name = $"{package}.{version}.nupkg";
            var path = Path.Combine(feed, name);
            if (File.Exists(path)) continue;
            Console.WriteLine($"[RuntimeBuilder][Download] Package={name}");
            await DotNetRelease.DownloadAsync(client, new Uri($"https://api.nuget.org/v3-flatcontainer/{package}/{version}/{name}"), path, token);
        }
    }

    private static void CopySymbol(string source, string directory)
    {
        if (File.Exists(source))
            Copy(source, directory);
    }

    private static void Copy(string source, string directory)
    {
        Directory.CreateDirectory(directory);
        File.Copy(source, Path.Combine(directory, Path.GetFileName(source)), overwrite: true);
    }
}
