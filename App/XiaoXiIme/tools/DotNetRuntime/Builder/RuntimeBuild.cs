using System.Diagnostics;

namespace XiaoXiIme.RuntimeBuilder;

internal static class RuntimeBuild
{
    internal static async Task BuildAsync(string builder, string output, string source, CancellationToken token)
    {
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any() &&
            !Directory.Exists(Path.Combine(output, "packs", "XiaoXiIme.NativeAOT.win-x64")))
            throw new IOException($"请指定空目录或已有的小希 SDK 目录：{output}");

        using var client = new HttpClient();
        var release = await DotNetRelease.LatestAsync(client, token);
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XiaoXiIme", "RuntimeBuild");
        var runtime = Path.Combine(cache, "runtime");
        var compiler = Path.Combine(cache, "ilc", release.Runtime);
        Directory.CreateDirectory(cache);
        Console.WriteLine($"[RuntimeBuilder] Sdk={release.Sdk} Runtime={release.Runtime} Cache={cache} Output={output}");

        await PrepareSourceAsync(source, runtime, Path.Combine(builder, "..", "patch"), release.Runtime, token);
        await BuildNativeAsync(runtime, "x86", "clr.nativeaotruntime", token);
        await BuildNativeAsync(runtime, "x64", "clr.nativeaotruntime+clr.jit+clr.alljits", token);

        var native = Path.Combine(runtime, "artifacts", "bin", "coreclr", "windows.x64.Release", "xiaoxiime");
        var toolset = await File.ReadAllTextAsync(Path.Combine(runtime, "artifacts", "toolset", "sdk.txt"), token);
        await RunAsync(runtime, token, Path.Combine(toolset.Trim(), "dotnet.exe"), "publish",
            "src/coreclr/tools/aot/ILCompiler/ILCompiler.csproj", "-c", "Release", "-o", compiler,
            "-p:TargetOS=windows", "-p:TargetArchitecture=x64", "-p:RuntimeConfiguration=Release", $"-p:CoreCLRArtifactsPath={native}");

        await release.ExtractAsync(client, cache, output, token);
        await SdkAssembly.AssembleAsync(runtime, compiler, builder, output, release, client, token);
        Console.WriteLine($"[RuntimeBuilder] Output={output}");
    }

    private static async Task PrepareSourceAsync(string upstream, string runtime, string patch, string version, CancellationToken token)
    {
        var tag = $"v{version}";
        if (!Directory.Exists(Path.Combine(runtime, ".git")))
        {
            await RunAsync(Path.GetDirectoryName(runtime)!, token, "git", "clone", "--no-local", "--depth=1", "--branch", tag,
                "-c", "core.longpaths=true", "-c", "core.autocrlf=false", upstream, runtime);
        }
        else
        {
            // 只还原工具专用检出中的源码，保留上游构建产生的增量缓存。
            await RunAsync(runtime, token, "git", "fetch", "--depth=1", upstream, $"refs/tags/{tag}");
            await RunAsync(runtime, token, "git", "checkout", "--force", "--detach", "FETCH_HEAD");
        }
        await RunAsync(runtime, token, "git", "apply", "--index", Path.Combine(patch, "imm32.patch"), Path.Combine(patch, "emitters.patch"));
    }

    private static Task BuildNativeAsync(string runtime, string architecture, string subset, CancellationToken token) =>
        RunAsync(runtime, token, "powershell.exe", "-NoProfile", "-NonInteractive", "-File", "eng/build.ps1",
            "-subset", subset, "-arch", architecture, "-configuration", "Release", "-runtimeConfiguration", "Release",
            "/p:BuildSubdirectory=xiaoxiime");

    private static async Task RunAsync(string directory, CancellationToken token, string executable, params string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in new[] { "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath", "DOTNET_HOST_PATH",
                     "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR", "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR", "DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER" })
            start.Environment.Remove(key);

        Console.WriteLine($"[RuntimeBuilder][Run] Directory={directory} File={executable} Arguments={string.Join(' ', arguments)}");
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"无法启动 {executable}，目录：{directory}");
        try
        {
            await process.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{executable} 执行失败，退出码 {process.ExitCode}，目录：{directory}。请查看上方构建输出。");
    }
}
