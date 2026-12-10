using System.Runtime.InteropServices;

namespace DllNotificationDemo;

internal static class ModuleRelease
{
    private const uint UnchangedRefCount = 0x00000002;
    private const int ErrorModNotFound = 126;
    private const int MaxReleaseAttempts = 100;

    internal static string CheckLoadState(string path, nint address)
    {
        if (GetModuleHandleExW(UnchangedRefCount, path, out var current))
            return current == address ? "仍在原基址" : "已加载，基址不同";

        var error = Marshal.GetLastPInvokeError();
        return error == ErrorModNotFound ? "未加载" : $"查询失败（Win32 {error}）";
    }

    internal static string Release(string path, nint address)
    {
        var completed = 0;
        while (true)
        {
            if (!GetModuleHandleExW(UnchangedRefCount, path, out var current))
            {
                var error = Marshal.GetLastPInvokeError();
                return error == ErrorModNotFound ? $"释放 {completed} 次：未找到模块" :
                    $"释放 {completed} 次：查询失败（Win32 {error}）";
            }

            if (current != address)
                return $"释放 {completed} 次：模块基址已变化";

            if (completed == MaxReleaseAttempts)
                return $"已达 {MaxReleaseAttempts} 次上限，仍在原基址";

            // The handle is borrowed; this intentionally decrements references the application may not own.
            var status = LdrUnloadDll(current);
            if (status < 0)
                return $"第 {completed + 1} 次释放失败（NTSTATUS 0x{status:X8}）";

            completed++;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetModuleHandleExW(uint flags, string moduleName, out nint module);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int LdrUnloadDll(nint module);
}
