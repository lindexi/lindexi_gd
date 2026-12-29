using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NativeAotImm32ThreadExit;

internal static unsafe class Exports
{
    private const string UiClass = "AotExitRepro";

    [UnmanagedCallersOnly(EntryPoint = "ImeInquire", CallConvs = [typeof(CallConvStdcall)])]
    private static int Inquire(uint* info, char* className, uint flags)
    {
        nint procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProc;
        if (info == null || className == null || GetModuleHandleEx(6, procedure, out var module) == 0)
            return 0;

        fixed (char* name = UiClass)
        {
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass), Style = 0x10000, Procedure = procedure,
                ExtraWindowBytes = 2 * sizeof(nint), Instance = module, Name = name,
            };
            if (RegisterClassEx(&windowClass) == 0 && Marshal.GetLastPInvokeError() != 1410)
                return 0;
        }

        var fields = new Span<uint>(info, 7);
        fields.Clear();
        fields[0] = sizeof(uint);
        fields[1] = 0x00080000; // IME_PROP_UNICODE
        fields[2] = 1; // IME_CMODE_NATIVE
        UiClass.AsSpan().CopyTo(new Span<char>(className, 16));
        className[UiClass.Length] = '\0';
        return 1;
    }

    [UnmanagedCallersOnly(EntryPoint = "ImeSelect", CallConvs = [typeof(CallConvStdcall)])]
    private static int Select(nint context, int select) => 1;

    [UnmanagedCallersOnly(EntryPoint = "ImeSetActiveContext", CallConvs = [typeof(CallConvStdcall)])]
    private static int SetActiveContext(nint context, int active) => 1;

    [UnmanagedCallersOnly(EntryPoint = "ImeDestroy", CallConvs = [typeof(CallConvStdcall)])]
    private static int Destroy(uint reserved) => 1;

    [UnmanagedCallersOnly(EntryPoint = "ImeProcessKey", CallConvs = [typeof(CallConvStdcall)])]
    private static int ProcessKey(nint context, uint key, nint lParam, nint keyState) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeToAsciiEx", CallConvs = [typeof(CallConvStdcall)])]
    private static uint ToAscii(uint key, uint scan, nint keyState, nint messages, uint state, nint context) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeConfigure", CallConvs = [typeof(CallConvStdcall)])]
    private static int Configure(nint layout, nint window, uint mode, nint data) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeConversionList", CallConvs = [typeof(CallConvStdcall)])]
    private static uint ConversionList(nint context, nint source, nint output, uint size, uint flags) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeEscape", CallConvs = [typeof(CallConvStdcall)])]
    private static nint Escape(nint context, uint escape, nint data) => 0;

    [UnmanagedCallersOnly(EntryPoint = "NotifyIME", CallConvs = [typeof(CallConvStdcall)])]
    private static int Notify(nint context, uint action, uint index, uint value) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeRegisterWord", CallConvs = [typeof(CallConvStdcall)])]
    private static int RegisterWord(nint reading, uint style, nint word) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeUnregisterWord", CallConvs = [typeof(CallConvStdcall)])]
    private static int UnregisterWord(nint reading, uint style, nint word) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeGetRegisterWordStyle", CallConvs = [typeof(CallConvStdcall)])]
    private static uint GetRegisterWordStyle(uint count, nint styles) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeEnumRegisterWord", CallConvs = [typeof(CallConvStdcall)])]
    private static uint EnumRegisterWord(nint callback, nint reading, uint style, nint word, nint data) => 0;

    [UnmanagedCallersOnly(EntryPoint = "ImeSetCompositionString", CallConvs = [typeof(CallConvStdcall)])]
    private static int SetCompositionString(nint context, uint index, nint composition, uint size, nint reading, uint readingSize) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam) =>
        DefWindowProc(window, message, wParam, lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        internal uint Size, Style;
        internal nint Procedure;
        internal int ExtraClassBytes, ExtraWindowBytes;
        internal nint Instance, Icon, Cursor, Background, Menu;
        internal char* Name;
        internal nint SmallIcon;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleExW", ExactSpelling = true)]
    private static extern int GetModuleHandleEx(uint flags, nint address, out nint module);

    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassEx(WindowClass* windowClass);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", ExactSpelling = true)]
    private static extern nint DefWindowProc(nint window, uint message, nuint wParam, nint lParam);
}
