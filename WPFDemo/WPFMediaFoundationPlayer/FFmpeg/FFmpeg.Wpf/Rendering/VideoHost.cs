using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FFmpeg.Wpf;

internal sealed class VideoHost(Action destroying) : HwndHost
{
    protected override unsafe HandleRef BuildWindowCore(HandleRef parent)
    {
        var window = PInvoke.CreateWindowEx(0, "STATIC", "",
            WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_CLIPSIBLINGS,
            0, 0, 1, 1, new HWND(parent.Handle), default, PInvoke.GetModuleHandle((string?)null), null);
        if (window.IsNull) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new HandleRef(this, (nint)window.Value);
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        destroying();
        if (!PInvoke.DestroyWindow(new HWND(window.Handle))) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
