using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BackupCodeApp.Core;

internal static class DirectoryPath
{
    internal static string Resolve(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return ResolveWindows(path);
        }

        var parent = Directory.GetParent(path);
        if (parent is null)
        {
            return path;
        }

        var entry = new DirectoryInfo(Path.Combine(Resolve(parent.FullName), Path.GetFileName(path)));
        return entry.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? Resolve(target.FullName)
            : entry.FullName;
    }

    [SupportedOSPlatform("windows")]
    private static string ResolveWindows(string path)
    {
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        const uint shareReadWriteDelete = 7;
        const string extendedPrefix = @"\\?\";
        const string extendedUncPrefix = @"\\?\UNC\";
        var nativePath = path.StartsWith(extendedPrefix, StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? extendedUncPrefix + path[2..]
            : extendedPrefix + path;

        using var handle = CreateFileW(nativePath, 0, shareReadWriteDelete, IntPtr.Zero,
            openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var buffer = new StringBuilder(260);
        while (true)
        {
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            if (length < buffer.Capacity)
            {
                var resolved = buffer.ToString();
                return resolved.StartsWith(extendedUncPrefix, StringComparison.OrdinalIgnoreCase)
                    ? @"\\" + resolved[extendedUncPrefix.Length..]
                    : resolved.StartsWith(extendedPrefix, StringComparison.Ordinal)
                        ? resolved[extendedPrefix.Length..]
                        : resolved;
            }

            buffer.EnsureCapacity(checked((int)length + 1));
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] StringBuilder path,
        uint pathLength, uint flags);
}
