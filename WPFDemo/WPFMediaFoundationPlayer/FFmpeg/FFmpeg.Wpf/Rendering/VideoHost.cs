using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using FFmpeg.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace FFmpeg.Wpf;

internal sealed class VideoHost(Action destroying, Action<Exception> reportFailure) : HwndHost
{
    private nint _childWindow;

    protected override unsafe HandleRef BuildWindowCore(HandleRef parent)
    {
        var window = PInvoke.CreateWindowEx(0, "STATIC", "",
            WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_CLIPSIBLINGS,
            0, 0, 1, 1, new HWND(parent.Handle), default, PInvoke.GetModuleHandle((string?)null), null);
        if (window.IsNull) throw new Win32Exception(Marshal.GetLastWin32Error());
        _childWindow = (nint)window.Value;
        return new HandleRef(this, _childWindow);
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        Exception? failure = null;
        StopForWindow(window.Handle, ref failure);
        ExceptionBoundary.Capture(ref failure, () =>
        {
            if (!PInvoke.DestroyWindow(new HWND(window.Handle))) throw new Win32Exception(Marshal.GetLastWin32Error());
        });
        ReportDestructionFailure(failure);
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        var result = base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        if (msg == PInvoke.WM_NCDESTROY)
        {
            // Parent-driven destruction clears HwndHost.Handle without calling DestroyWindowCore.
            Exception? failure = null;
            StopForWindow(hwnd, ref failure);
            ReportDestructionFailure(failure);
        }
        return result;
    }

    private void StopForWindow(nint hwnd, ref Exception? failure)
    {
        if (_childWindow != hwnd) return;
        _childWindow = 0;
        ExceptionBoundary.Capture(ref failure, destroying);
    }

    private void ReportDestructionFailure(Exception? failure)
    {
        if (failure is not { } error) return;

        // HwndHost can call this from window teardown. Do not invoke application code on that stack.
        try
        {
            var notification = Dispatcher.InvokeAsync(() => reportFailure(error));
            if (notification.Status != System.Windows.Threading.DispatcherOperationStatus.Aborted) return;
        }
        catch (Exception dispatchError) when (ExceptionBoundary.IsManagedFailure(dispatchError))
        {
            error = new AggregateException(error, dispatchError);
        }
        Trace.TraceError("FFmpeg hwnd.destroy: exception={0} hresult=0x{1:X8}", error.GetType().Name, error.HResult);
    }
}
