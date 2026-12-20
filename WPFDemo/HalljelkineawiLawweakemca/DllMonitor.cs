using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace DllNotificationDemo;

internal sealed unsafe class DllMonitor : IDisposable
{
    private const int Capacity = 256;
    private const int PathCapacity = 4096;
    private const int NameCapacity = 260;
    private State* _state;
    private nint _cookie;

    private readonly AutoResetEvent _ready = new(false);

    private DllMonitor(State* state) => _state = state;

    internal int DroppedCount => _state->Dropped;
    internal void WaitForWork() => _ready.WaitOne();
    internal void WakeWorker() => _ready.Set();

    internal static bool TryStart(out DllMonitor monitor, out int status)
    {
        // JIT the callback before registering it; the loader may call it under its lock.
        RuntimeHelpers.PrepareMethod(typeof(DllMonitor).GetMethod(nameof(OnNotification), BindingFlags.NonPublic | BindingFlags.Static)!.MethodHandle);
        var setEvent = (delegate* unmanaged[Stdcall]<nint, int>)NativeLibrary.GetExport(GetModuleHandleW("kernel32.dll"), "SetEvent");
        var state = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State) + (nuint)(sizeof(Slot) * Capacity));
        monitor = new DllMonitor(state);
        state->Signal = setEvent;
        state->Event = monitor._ready.SafeWaitHandle.DangerousGetHandle();
        status = LdrRegisterDllNotification(0, &OnNotification, state, out monitor._cookie);
        if (status >= 0)
            return true;

        monitor._ready.Dispose();
        NativeMemory.Free(state);
        monitor._state = null;
        return false;
    }

    internal bool TryRead(out ModuleNotification notification)
    {
        var read = _state->Read;
        if (read == _state->Write)
        {
            notification = default;
            return false;
        }

        var slot = (Slot*)(_state + 1) + read;
        notification = new ModuleNotification(slot->Reason == 1, slot->Address, slot->Size,
            new string(slot->Name, 0, slot->NameLength), new string(slot->Path, 0, slot->PathLength), slot->CompletePath);
        _state->Read = (read + 1) % Capacity;
        return true;
    }

    public void Dispose()
    {
        // On failure the callback may still be registered, so its buffer must stay valid.
        if (_state != null && LdrUnregisterDllNotification(_cookie) >= 0)
        {
            NativeMemory.Free(_state);
            _state = null;
            _ready.Dispose();
        }
        else if (_state != null)
        {
            // The registered callback still has the raw event handle.
            _ready.SafeWaitHandle.SetHandleAsInvalid();
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static void OnNotification(uint reason, NotificationData* data, void* context)
    {
        if (reason != 1 && reason != 2)
            return;

        // The loader serializes producers. Only this callback writes Write and only the worker writes Read.
        var state = (State*)context;
        var write = state->Write;
        var next = (write + 1) % Capacity;
        if (next == state->Read)
        {
            state->Dropped++;
            return;
        }

        var slot = (Slot*)(state + 1) + write;
        slot->Reason = reason;
        slot->Address = data->DllBase;
        slot->Size = data->SizeOfImage;
        var path = data->FullDllName;
        var name = data->BaseDllName;
        int pathLength = path != null && path->Buffer != null ? path->Length / 2 : 0;
        int nameLength = name != null && name->Buffer != null ? name->Length / 2 : 0;
        slot->CompletePath = pathLength > 0 && pathLength <= PathCapacity;
        slot->PathLength = pathLength > PathCapacity ? PathCapacity : pathLength;
        slot->NameLength = nameLength > NameCapacity ? NameCapacity : nameLength;
        for (var i = 0; i < slot->PathLength; i++)
            slot->Path[i] = path->Buffer[i];
        for (var i = 0; i < slot->NameLength; i++)
            slot->Name[i] = name->Buffer[i];
        state->Write = next;
        state->Signal(state->Event);
    }

    // Pad the header so the following slots are pointer-aligned on both x86 and x64.
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct State
    {
        internal volatile int Read;
        internal volatile int Write;
        internal volatile int Dropped;
        internal delegate* unmanaged[Stdcall]<nint, int> Signal;
        internal nint Event;
    }

    private struct Slot
    {
        internal nint Address;
        internal uint Reason;
        internal uint Size;
        internal int PathLength;
        internal int NameLength;
        internal bool CompletePath;
        internal fixed char Path[PathCapacity];
        internal fixed char Name[NameCapacity];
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

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string moduleName);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int LdrRegisterDllNotification(uint flags,
        delegate* unmanaged[Stdcall]<uint, NotificationData*, void*, void> callback, void* context, out nint cookie);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int LdrUnregisterDllNotification(nint cookie);
}

internal readonly record struct ModuleNotification(bool Loaded, nint Address, uint Size, string Name, string Path, bool CompletePath);
