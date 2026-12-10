using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DllNotificationDemo.Interop;

internal static unsafe class NotificationExports
{
    private const int Capacity = 256;
    private const uint Loaded = 1;
    private const uint Unloaded = 2;
    private const uint ZeroInit = 0x0040;
    private const int StatusNoMemory = unchecked((int)0xC0000017);

    [UnmanagedCallersOnly(EntryPoint = "DllNotifications_Start", CallConvs = [typeof(CallConvCdecl)])]
    internal static int Start(State** handle)
    {
        *handle = null;
        var state = (State*)LocalAlloc(ZeroInit, (nuint)(sizeof(State) + sizeof(NativeNotification) * Capacity));
        if (state == null)
            return StatusNoMemory;

        nint cookie;
        var status = LdrRegisterDllNotification(0, &OnNotification, state, &cookie);
        if (status < 0)
            LocalFree(state);
        else
        {
            state->Cookie = cookie;
            *handle = state;
        }
        return status;
    }

    [UnmanagedCallersOnly(EntryPoint = "DllNotifications_Stop", CallConvs = [typeof(CallConvCdecl)])]
    internal static int Stop(State* state)
    {
        // Failed unregistration can leave the callback active; keep its state alive in that case.
        var status = LdrUnregisterDllNotification(state->Cookie);
        if (status >= 0)
            LocalFree(state);
        return status;
    }

    [UnmanagedCallersOnly(EntryPoint = "DllNotifications_TryRead", CallConvs = [typeof(CallConvCdecl)])]
    internal static int TryRead(State* state, NativeNotification* notification)
    {
        var read = state->Read;
        if (read == state->Write)
            return 0;

        *notification = *((NativeNotification*)(state + 1) + read);
        state->Read = (read + 1) & (Capacity - 1);
        return 1;
    }

    [UnmanagedCallersOnly(EntryPoint = "DllNotifications_GetDroppedCount", CallConvs = [typeof(CallConvCdecl)])]
    internal static int GetDroppedCount(State* state) => state->Dropped;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnNotification(uint reason, NotificationData* data, State* state)
    {
        if ((reason != Loaded && reason != Unloaded) || data == null || data->DllBase == 0)
            return;

        // The loader serializes callbacks. Publish the index only after the slot is complete.
        var write = state->Write;
        var next = (write + 1) & (Capacity - 1);
        if (next == state->Read)
        {
            state->Dropped++;
            return;
        }

        var slot = (NativeNotification*)(state + 1) + write;
        slot->Reason = reason;
        slot->Address = data->DllBase;
        slot->Size = data->SizeOfImage;
        var path = data->FullDllName;
        var name = data->BaseDllName;
        var pathLength = path != null && path->Buffer != null ? path->Length / sizeof(char) : 0;
        var nameLength = name != null && name->Buffer != null ? name->Length / sizeof(char) : 0;
        slot->CompletePath = pathLength > 0 && pathLength <= NativeNotification.PathCapacity ? 1 : 0;
        slot->PathLength = pathLength > NativeNotification.PathCapacity ? NativeNotification.PathCapacity : pathLength;
        slot->NameLength = nameLength > NativeNotification.NameCapacity ? NativeNotification.NameCapacity : nameLength;
        for (var i = 0; i < slot->PathLength; i++)
            slot->Path[i] = path->Buffer[i];
        for (var i = 0; i < slot->NameLength; i++)
            slot->Name[i] = name->Buffer[i];
        state->Write = next;
    }

    internal struct State
    {
        internal nint Cookie;
        internal volatile int Read;
        internal volatile int Write;
        internal volatile int Dropped;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationData
    {
        internal uint Flags;
        internal UnicodeString* FullDllName;
        internal UnicodeString* BaseDllName;
        internal nint DllBase;
        internal uint SizeOfImage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        internal ushort Length;
        internal ushort MaximumLength;
        internal char* Buffer;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void* LocalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void* LocalFree(void* memory);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int LdrRegisterDllNotification(uint flags,
        delegate* unmanaged[Stdcall]<uint, NotificationData*, State*, void> callback, State* context, nint* cookie);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int LdrUnregisterDllNotification(nint cookie);
}
