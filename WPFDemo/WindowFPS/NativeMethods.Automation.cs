using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using WinRT;

namespace WindowFPS;

internal static partial class NativeMethods
{
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindow(nint window);

    internal static GraphicsCaptureItem CreateCaptureItem(nint window)
    {
        var factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var itemId = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        Marshal.ThrowExceptionForHR(factory.CreateForWindow(window, in itemId, out var item));
        try
        {
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    internal static bool TryConfigureAutomationOverlay(nint window)
    {
        const int extendedStyleIndex = -20;
        const int noActivate = 0x08000000;
        const uint excludeFromCapture = 0x11;

        var style = GetWindowLong(window, extendedStyleIndex);
        if (style == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            return false;
        }

        var previousStyle = SetWindowLong(window, extendedStyleIndex, style | noActivate);
        return (previousStyle != 0 || Marshal.GetLastPInvokeError() == 0) &&
               SetWindowDisplayAffinity(window, excludeFromCapture);
    }

    internal static void AttachParentConsole()
    {
        if (GetStdHandle(-11) == 0 && GetStdHandle(-12) == 0)
        {
            AttachConsole(uint.MaxValue);
        }
    }

    [ComImport]
    [Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(nint window, in Guid iid, out nint item);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);
}
