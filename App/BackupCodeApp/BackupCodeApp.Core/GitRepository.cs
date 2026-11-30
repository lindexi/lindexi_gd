using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace BackupCodeApp.Core;

internal sealed record GitRepository(string Root, string RelativePath, string? Commit, string? RemoteUrl, string? Issue)
{
    internal static async Task<GitRepository?> ReadAsync(string target, CancellationToken cancellationToken)
    {
        var probe = await RunAsync(target, cancellationToken, "rev-parse", "--show-toplevel").ConfigureAwait(false);
        if (probe.ExitCode == 128 && probe.StandardError.StartsWith("fatal: not a git repository", StringComparison.Ordinal))
        {
            return null;
        }

        var root = probe.GetRequiredOutput();
        var relativePath = Path.GetRelativePath(root, target).Replace(Path.DirectorySeparatorChar, '/');
        var commit = await RunAsync(target, cancellationToken, "rev-parse", "--verify", "HEAD^{commit}")
            .ConfigureAwait(false);
        var remote = await RunAsync(target, cancellationToken, "config", "--local", "--no-includes",
            "--get", "remote.origin.url").ConfigureAwait(false);

        return new GitRepository(root, relativePath, commit.ExitCode == 0 ? commit.Output : null,
            remote.ExitCode == 0 ? remote.Output : null,
            commit.ExitCode != 0 ? commit.Error : remote.ExitCode is not (0 or 1) ? remote.Error : null);
    }

    private static async Task<GitResult> RunAsync(string workingDirectory, CancellationToken cancellationToken,
        params string[] arguments)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment.Remove("GIT_DIR");
        startInfo.Environment.Remove("GIT_WORK_TREE");
        startInfo.Environment.Remove("GIT_COMMON_DIR");
        startInfo.Environment["LC_ALL"] = "C";
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_NO_LAZY_FETCH"] = "1";
        startInfo.Environment["GIT_OPTIONAL_LOCKS"] = "0";

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new IOException(Messages.Get("GitStartError"), ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), stdout, stderr).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // Git exited between the state check and termination.
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new IOException(Messages.Get("GitTimeout"));
        }

        return new GitResult(process.ExitCode, (await stdout.ConfigureAwait(false)).TrimEnd('\r', '\n'),
            (await stderr.ConfigureAwait(false)).TrimEnd());
    }

    private sealed record GitResult(int ExitCode, string Output, string StandardError)
    {
        internal string Error => string.IsNullOrWhiteSpace(StandardError)
            ? string.Format(Messages.Get("GitExitCode"), ExitCode)
            : StandardError;

        internal string GetRequiredOutput() => ExitCode == 0 && !string.IsNullOrEmpty(Output)
            ? Output
            : throw new IOException(Error);
    }
}
