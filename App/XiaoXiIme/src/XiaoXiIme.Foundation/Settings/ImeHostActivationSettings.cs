using System.Runtime.Versioning;
using Microsoft.Win32;

namespace XiaoXiIme.Foundation;

/// <summary>Stores the administrator-selected launcher and per-user demand-start state.</summary>
[SupportedOSPlatform("windows")]
public static class ImeHostActivationSettings
{
    private const string RegistryPath = @"SOFTWARE\XiaoXiIme\HostActivation";
    private const string LauncherValue = "LauncherPath";

    /// <summary>Registers the launcher selected by the elevated product installer.</summary>
    public static void RegisterLauncher(string launcher)
    {
        if (!IsLocalLauncher(launcher))
        {
            throw new ArgumentException("Expected an absolute local XiaoXiIme.exe path.", nameof(launcher));
        }

        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.CreateSubKey(RegistryPath);
        key.SetValue(LauncherValue, launcher, RegistryValueKind.String);
    }

    /// <summary>Removes the launcher registration on uninstall.</summary>
    public static void UnregisterLauncher()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(RegistryPath, writable: true);
        key?.DeleteValue(LauncherValue, throwOnMissingValue: false);
    }

    /// <summary>Reads only the machine-wide launcher registration, without expanding variables.</summary>
    public static string? ReadLauncher()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(RegistryPath);
        var launcher = key?.GetValue(LauncherValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        return launcher is not null && IsLocalLauncher(launcher) ? launcher : null;
    }

    /// <summary>Indicates whether the user explicitly stopped automatic startup.</summary>
    public static bool IsSuppressed()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return key?.GetValue("Suppressed") is 1;
    }

    /// <summary>Updates the user's demand-start preference without changing the installed layout.</summary>
    public static void SetSuppressed(bool suppressed)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        key.SetValue("Suppressed", suppressed ? 1 : 0, RegistryValueKind.DWord);
    }

    /// <summary>Reads the last demand-start claim for the current Windows session.</summary>
    public static long ReadLastAttempt(int sessionId)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
        return key?.GetValue($"LastAttempt-{sessionId}") is long ticks ? ticks : -1;
    }

    /// <summary>Records a demand-start claim while holding the session's launch mutex.</summary>
    public static void RecordAttempt(int sessionId, long ticks)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
        key.SetValue($"LastAttempt-{sessionId}", ticks, RegistryValueKind.QWord);
    }

    /// <summary>Checks the fixed executable name and rejects relative, device, network and stream paths.</summary>
    public static bool IsLocalLauncher(string path) =>
        OperatingSystem.IsWindows() && path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        path[2] == '\\' && path.AsSpan(2).IndexOfAny(':', '%', '/') < 0 &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(path), "XiaoXiIme.exe", StringComparison.OrdinalIgnoreCase);
}
