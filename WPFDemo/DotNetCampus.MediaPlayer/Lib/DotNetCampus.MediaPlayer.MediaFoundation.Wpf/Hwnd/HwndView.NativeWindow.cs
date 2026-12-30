using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

public sealed partial class HwndView
{
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        const uint WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
        try
        {
            var hwnd = CreateWindowExW
            (
                0, "STATIC", null, WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
                0, 0, 0, 0, hwndParent.Handle, 0, 0, 0
            );
            if (hwnd == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            return new HandleRef(this, hwnd);
        }
        catch (Exception error)
        {
            Trace.WriteLine($"[HwndView][BuildWindowCore] Parent={hwndParent.Handle} {error}");
            throw;
        }
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        try
        {
            Close();
        }
        catch (Exception error)
        {
            ReportWarning(nameof(Close), error);
        }
        finally
        {
            try
            {
                if (!DestroyWindow(hwnd.Handle))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            catch (Exception error)
            {
                ReportWarning(nameof(DestroyWindow), error);
            }
        }
    }

    protected override nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_SIZE = 0x0005;
        try
        {
            if (msg == WM_SIZE)
            {
                ResizeVideo();
            }

            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
        }
        catch (Exception error)
        {
            ReportWarning(nameof(WndProc), error);
            handled = false;
            return 0;
        }
    }

    private void OnVideoSizeChanged(object? sender, EventArgs e)
    {
        if (sender == _playback?.Session)
        {
            ResizeVideo();
        }
    }

    private void ResizeVideo()
    {
        if (_playback?.Session is not { } session)
        {
            return;
        }

        try
        {
            if (!GetClientRect(Handle, out var rect))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            session.Resize(rect.Right, rect.Bottom);
        }
        catch (Exception error)
        {
            ReportWarning(nameof(ResizeVideo), error);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        internal int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW
    (
        uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter
    );

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetClientRect(nint hwnd, out ClientRect rect);
}
