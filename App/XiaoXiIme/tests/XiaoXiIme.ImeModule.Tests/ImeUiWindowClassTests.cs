using System.Runtime.InteropServices;
using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeModule.Tests;

public class ImeUiWindowClassTests
{
    private const uint WmImeChar = 0x0286;
    private const uint WmChar = 0x0102;
    private const uint WmSetText = 0x000C;
    private const uint WmGetTextLength = 0x000E;

    [Fact]
    public void ImeUiWindow_WhenImeCharArrives_DoesNotQueueAnotherCharacter()
    {
        WithImeUiWindow(window =>
        {
            SendMessage(window, WmImeChar, 'A', 1);

            Assert.False(RemoveQueuedCharacter(window));
        });
    }

    [Fact]
    public void DefaultWindowProcedure_WhenImeCharArrives_QueuesCharacter()
    {
        WithImeUiWindow(window =>
        {
            DefWindowProc(window, WmImeChar, 'A', 1);

            Assert.True(RemoveQueuedCharacter(window));
        });
    }

    [Fact]
    public unsafe void ImeUiWindow_WhenOrdinaryMessageArrives_UsesDefaultWindowProcedure()
    {
        WithImeUiWindow(window =>
        {
            const string title = "IME UI";
            fixed (char* text = title)
            {
                SendMessage(window, WmSetText, 0, (nint)text);
            }

            Assert.Equal((nint)title.Length, SendMessage(window, WmGetTextLength, 0, 0));
        });
    }

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint window);

    private delegate nint WindowProc(nint window, uint message, nuint request, nint data);

    [Theory]
    [InlineData(1, 24, 44)]
    [InlineData(0, 24, null)]
    [InlineData(1, 0, null)]
    public void QueryCompositionStartUsesFirstCharacterAndLineHeight(int handled, int height, int? bottom)
    {
        WindowProc procedure = (hwnd, message, request, data) =>
        {
            if (message != 0x0288) return DefWindowProc(hwnd, message, request, data);
            if (request != 6 || data == 0 || Marshal.ReadInt32(data) != 36 || Marshal.ReadInt32(data, 4) != 0) return 0;
            var point = new Point { X = 12, Y = 20 };
            if (!InputTargetMethods.ClientToScreen(hwnd, ref point)) return 0;
            Marshal.WriteInt32(data, 8, point.X);
            Marshal.WriteInt32(data, 12, point.Y);
            Marshal.WriteInt32(data, 16, height);
            return handled;
        };
        var window = CreateWindowEx(0, "STATIC", null, 0x80000000, 100, 200, 300, 300, 0, 0, 0, 0);
        Assert.NotEqual(0, window);
        var previous = SetFocus(window);
        try
        {
            var callback = Marshal.GetFunctionPointerForDelegate(procedure);
            Assert.NotEqual(0, nint.Size == 4 ? SetWindowLong(window, -4, (int)callback) : SetWindowLongPtr(window, -4, callback));
            Assert.Equal(bottom, ImeCandidateAnchorReader.QueryStart(window)?.Y);
        }
        finally
        {
            SetFocus(previous);
            DestroyWindow(window);
            GC.KeepAlive(procedure);
        }
    }

    private static void WithImeUiWindow(Action<nint> test)
    {
        // A managed unittest callback thunk has no native IME module handle for class registration.
        var window = CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            var previous = nint.Size == 4
                ? SetWindowLong(window, -4, (int)ImeUiWindowClass.WindowProcedure)
                : SetWindowLongPtr(window, -4, ImeUiWindowClass.WindowProcedure);
            Assert.NotEqual(0, previous);
            test(window);
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    private static bool RemoveQueuedCharacter(nint window) => PeekMessage(out _, window, WmChar, WmChar, 1);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string? name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out WindowMessage message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        internal nint Window;
        internal uint Message;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal Point Point;
        internal uint Private;
    }
}
