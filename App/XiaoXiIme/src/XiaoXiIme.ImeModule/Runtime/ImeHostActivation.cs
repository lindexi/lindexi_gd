using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeModule;

[SupportedOSPlatform("windows")]
internal static class ImeHostActivation
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(5);

    internal static async Task<bool> WaitForInputAsync(Func<bool> isCurrent, Func<Task<bool>> ensureReadyAsync, Func<Task> sendAsync)
    {
        if (!isCurrent() || !await ensureReadyAsync().ConfigureAwait(false) || !isCurrent())
        {
            return false;
        }

        await sendAsync().ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> EnsureReadyAsync(XiaoXiImeIpcClient client)
    {
        if (await IsReadyAsync(client).ConfigureAwait(false))
        {
            return true;
        }

        try
        {
            if (!RequestStart())
            {
                return false;
            }

            return (await client.WaitUntilReadyAsync(StartupBudget).ConfigureAwait(false)).IsRunning;
        }
        catch (Exception error) when (ImeHostBridge.IsHostUnavailable(error) ||
                                      error is UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            ImeLifecycleDiagnostics.RecordFailure(nameof(EnsureReadyAsync), error);
            return false;
        }
    }

    private static async Task<bool> IsReadyAsync(XiaoXiImeIpcClient client)
    {
        try
        {
            return (await client.GetHostStatusAsync().ConfigureAwait(false)).IsRunning;
        }
        catch (Exception error) when (ImeHostBridge.IsHostUnavailable(error))
        {
            return false;
        }
    }

    internal static bool IsRateLimited(long now, long previous) =>
        previous >= 0 && now >= previous && now - previous < RetryInterval.TotalMilliseconds;

    private static bool RequestStart()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var current = Process.GetCurrentProcess();
        var sessionId = current.SessionId;
        if (sessionId == 0 || identity.User is not { } sid || identity.IsSystem ||
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ||
            ImeHostActivationSettings.IsSuppressed())
        {
            return false;
        }

        using var mutex = new Mutex(false, $"Local\\XiaoXiIme_HostActivation_{sid.Value}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMilliseconds(50)))
            {
                return true;
            }
        }
        catch (AbandonedMutexException)
        {
        }

        try
        {
            if (ImeHostActivationSettings.IsSuppressed())
            {
                return false;
            }

            var now = Environment.TickCount64;
            var previous = ImeHostActivationSettings.ReadLastAttempt(sessionId);
            if (IsRateLimited(now, previous))
            {
                return true;
            }

            ImeHostActivationSettings.RecordAttempt(sessionId, now);
            var launcher = ImeHostActivationSettings.ReadLauncher();
            if (launcher is null || !File.Exists(launcher))
            {
                return false;
            }

            var info = new ProcessStartInfo(launcher)
            {
                WorkingDirectory = Path.GetDirectoryName(launcher),
                UseShellExecute = false,
            };
            info.ArgumentList.Add("ui");
            info.ArgumentList.Add("--demand-start");
            using var child = Process.Start(info);
            return child is not null;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
