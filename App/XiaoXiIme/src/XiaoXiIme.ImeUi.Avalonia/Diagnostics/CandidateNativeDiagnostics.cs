using System.Runtime.InteropServices;
using Avalonia.Controls;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeUi.Avalonia;

internal static class CandidateNativeDiagnostics
{
    internal static string Capture(CandidateWindow window)
    {
        var managed = $"avalonia={window.IsVisible} position={window.Position} size={window.Bounds.Size} scale={window.RenderScaling}";
        if (!OperatingSystem.IsWindows()) return managed;
        var hwnd = window.TryGetPlatformHandle()?.Handle ?? 0;
        managed += $" hwnd=0x{hwnd:X} foreground=0x{GetForegroundWindow():X}";
        if (!InputTargetMethods.IsWindow(hwnd)) return managed + " valid=False";
        var hr = DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int));
        var cloak = hr < 0 ? $"unknown:0x{hr:X}" : cloaked.ToString();
        var flags = GetWindowLongW(hwnd, -20);
        var native = $"{managed} native={IsWindowVisible(hwnd)} minimized={IsIconic(hwnd)} cloak={cloak} topmost={(flags & 8) != 0} exStyle=0x{flags:X}";
        if (!GetWindowRect(hwnd, out var rect)) return $"{native} rectError={Marshal.GetLastPInvokeError()}";
        native += $" rect={rect.Left},{rect.Top},{rect.Right},{rect.Bottom} intersectsMonitor={MonitorFromRect(ref rect, 0) != 0}";
        if (!window.IsVisible || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return native;

        // Hit testing samples do not establish that the compositor presented the pixels.
        var y = rect.Top + (rect.Bottom - rect.Top) / 2;
        var width = rect.Right - rect.Left;
        return $"{native} hitLeft={Hit(rect.Left + width / 4, y)} hitCenter={Hit(rect.Left + width / 2, y)} hitRight={Hit(rect.Right - width / 4 - 1, y)}";

        string Hit(int x, int cy)
        {
            var hit = WindowFromPoint(new Point { X = x, Y = cy });
            if (hit == 0) return "none";
            if (hit == hwnd || IsChild(hwnd, hit)) return "self";
            InputTargetMethods.GetWindowThreadProcessId(hit, out var pid);
            return $"0x{hit:X}:{pid}";
        }
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
}
