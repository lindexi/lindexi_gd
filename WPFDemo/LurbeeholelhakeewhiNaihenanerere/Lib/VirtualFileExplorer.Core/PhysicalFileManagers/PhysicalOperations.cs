using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VirtualFileExplorer.Core.PhysicalFileManagers;

internal static class PhysicalOperations
{
    internal static void CreateDirectory(string path)
    {
        // Directory.CreateDirectory treats an already-existing directory as success.
        if (OperatingSystem.IsWindows())
        {
            if (!CreateDirectoryWindows(path, IntPtr.Zero))
                throw Error(path);
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            if (MakeDirectoryUnix(path, 0x1FF) != 0)
                throw Error(path);
        }
        else
        {
            throw new PlatformNotSupportedException(Messages.Get("PhysicalOperationNotSupported"));
        }
    }

    internal static void Move(string source, string target, bool overwrite = false, bool caseOnly = false)
    {
        // Do not fall back to copy/delete when the paths are on different file systems.
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (!MoveFileWindows(source, target, overwrite ? 1 : 0))
                    throw Error(target);
                return;
            }
            if (OperatingSystem.IsLinux())
            {
                if (RenameLinux(-100, source, -100, target, overwrite ? 0u : 1u) != 0)
                    throw Error(target);
                return;
            }
            if (OperatingSystem.IsMacOS())
            {
                if (RenameMac(source, target, overwrite || caseOnly ? 0u : 4u) != 0)
                    throw Error(target);
                return;
            }
        }
        catch (EntryPointNotFoundException error)
        {
            throw new PlatformNotSupportedException(Messages.Get("PhysicalOperationNotSupported"), error);
        }
        throw new PlatformNotSupportedException(Messages.Get("PhysicalOperationNotSupported"));
    }

    private static IOException Error(string path)
    {
        var cause = new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException(Messages.Format("PhysicalOperationFailed", path, cause.Message), cause);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryWindows(string path, IntPtr attributes);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileWindows(string source, string target, int flags);

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int MakeDirectoryUnix(string path, uint mode);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameLinux(int sourceDirectory, string source, int targetDirectory, string target, uint flags);

    [DllImport("libc", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameMac(string source, string target, uint flags);
}
