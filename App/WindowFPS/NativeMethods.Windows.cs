using System.ComponentModel;
using System.IO;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowFPS;

internal static partial class NativeMethods
{
    internal static List<WindowTarget> GetWindowTargets()
    {
        var windows = new List<WindowTarget>();
        var title = new StringBuilder(512);
        var processNames = new Dictionary<int, string?>();
        var imagePath = new StringBuilder(32768);
        if (!EnumWindows((window, _) =>
        {
            var processId = GetWindowProcessId(window);
            if (processId != 0 && processId != Environment.ProcessId && IsWindowVisible(window) &&
                DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) >= 0 && cloaked == 0 &&
                GetWindowText(window, title, title.Capacity) > 0)
            {
                if (!processNames.TryGetValue(processId, out var processName))
                {
                    processName = GetProcessName(processId, imagePath);
                    processNames.Add(processId, processName);
                }
                windows.Add(new WindowTarget(window, processId, title.ToString(), processName));
            }

            return true;
        }, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "EnumWindows failed while listing monitoring targets.");
        }

        windows.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title));
        return windows;
    }

    internal static int GetWindowProcessId(nint window) => GetWindowThreadProcessId(window, out var processId) != 0 ? processId : 0;

    private static string? GetProcessName(int processId, StringBuilder imagePath)
    {
        const uint queryLimitedInformation = 0x1000;
        using var process = OpenProcess(queryLimitedInformation, false, processId);
        var size = imagePath.Capacity;
        return !process.IsInvalid && QueryFullProcessImageName(process, 0, imagePath, ref size)
            ? Path.GetFileName(imagePath.ToString())
            : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder title, int capacity);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}

internal sealed record WindowTarget(nint Handle, int ProcessId, string Title, string? ProcessName);
