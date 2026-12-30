using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace XiaoXiIme.ImeUi.Avalonia;

internal enum StatusInputMode
{
    English,
    Chinese,
    Uppercase
}

[SupportedOSPlatform("windows")]
internal static class ForegroundInputMode
{
    private const uint WmImeControl = 0x0283;
    private const nuint GetConversionMode = 0x0001;
    private const nuint SetConversionMode = 0x0002;
    private const nuint GetOpenStatus = 0x0005;
    private const nuint SetOpenStatus = 0x0006;
    private const int CapsLock = 0x14;

    internal static (StatusInputMode Mode, bool CanToggle) Read(bool toggle = false)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref info) || info.Focus == 0)
        {
            return (StatusInputMode.English, false);
        }

        var thread = GetWindowThreadProcessId(info.Focus, 0);
        var file = new StringBuilder(260);
        var capsLock = (GetKeyState(CapsLock) & 1) != 0;
        if (thread == 0 || ImmGetIMEFileName(GetKeyboardLayout(thread), file, (uint)file.Capacity) == 0 ||
            !string.Equals(Path.GetFileName(file.ToString()), "XiaoXiIme.ime", StringComparison.OrdinalIgnoreCase))
        {
            return (capsLock ? StatusInputMode.Uppercase : StatusInputMode.English, false);
        }

        var imeWindow = ImmGetDefaultIMEWnd(info.Focus);
        if (imeWindow == 0 || !TryControl(imeWindow, GetOpenStatus, 0, out var open) ||
            !TryControl(imeWindow, GetConversionMode, 0, out var conversion))
        {
            return (capsLock ? StatusInputMode.Uppercase : StatusInputMode.English, false);
        }

        var chinese = open != 0 && (conversion & 0x101) == 1;
        var canToggle = !capsLock && (conversion & 0x100) == 0;
        if (toggle && canToggle)
        {
            // Match the keyboard toggle: keep the context open and toggle only IME_CMODE_NATIVE.
            var nextConversion = chinese ? conversion & ~(nuint)1 : conversion | 1;
            if (TryControl(imeWindow, SetConversionMode, (nint)nextConversion, out var result) && result == 0 &&
                (open != 0 || TryControl(imeWindow, SetOpenStatus, 1, out result) && result == 0))
            {
                chinese = !chinese;
            }
        }

        return (capsLock ? StatusInputMode.Uppercase : chinese ? StatusInputMode.Chinese : StatusInputMode.English, canToggle);
    }

    private static bool TryControl(nint window, nuint command, nint value, out nuint result) =>
        SendMessageTimeout(window, WmImeControl, command, value, 0x22, 40, out result) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("user32.dll")]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("imm32.dll", EntryPoint = "ImmGetIMEFileNameW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ImmGetIMEFileName(nint layout, StringBuilder file, uint length);

    [DllImport("imm32.dll")]
    private static extern nint ImmGetDefaultIMEWnd(nint window);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);
}
