using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading;
using DllNotificationDemo.Interop;

namespace DllNotificationDemo;

internal sealed unsafe class DllMonitor : IDisposable
{
    private const int PollIntervalMilliseconds = 10;
    private readonly AutoResetEvent _ready = new(false);
    private nint _handle;
    private volatile int _droppedCount;

    private DllMonitor() { }

    internal int DroppedCount => _droppedCount;
    internal void WaitForWork() => _ready.WaitOne(PollIntervalMilliseconds);
    internal void WakeWorker() => _ready.Set();

    internal static bool TryStart([NotNullWhen(true)] out DllMonitor? monitor, out int status)
    {
        var instance = new DllMonitor();
        try
        {
            status = Start(out instance._handle);
            if (status >= 0)
            {
                monitor = instance;
                return true;
            }
        }
        catch (SystemException ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            instance.Dispose();
            throw;
        }

        instance.Dispose();
        monitor = null;
        return false;
    }

    internal bool TryRead(out ModuleNotification notification)
    {
        // Pass the UTF-16 buffers directly instead of marshalling the record as text.
        NativeNotification record;
        if (TryReadNative(_handle, &record) == 0)
        {
            _droppedCount = GetDroppedCount(_handle);
            notification = default;
            return false;
        }

        notification = new ModuleNotification(record.Reason == 1, record.Address, record.Size,
            new string(record.Name, 0, record.NameLength), new string(record.Path, 0, record.PathLength), record.CompletePath != 0);
        return true;
    }

    private int Stop()
    {
        if (_handle == 0)
            return 0;

        var status = StopNative(_handle);
        if (status >= 0)
            _handle = 0;
        return status;
    }

    public void Dispose()
    {
        var status = Stop();
        _ready.Dispose();
        if (status < 0)
            throw new InvalidOperationException($"取消注册 DLL 通知失败：NTSTATUS 0x{status:X8}");
    }

    private const string NativeLibraryName = "DllNotificationNative";

    [DllImport(NativeLibraryName, EntryPoint = "DllNotifications_Start", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static extern int Start(out nint handle);

    [DllImport(NativeLibraryName, EntryPoint = "DllNotifications_Stop", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static extern int StopNative(nint handle);

    [DllImport(NativeLibraryName, EntryPoint = "DllNotifications_TryRead", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static extern int TryReadNative(nint handle, NativeNotification* notification);

    [DllImport(NativeLibraryName, EntryPoint = "DllNotifications_GetDroppedCount", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static extern int GetDroppedCount(nint handle);
}

internal readonly record struct ModuleNotification(bool Loaded, nint Address, uint Size, string Name, string Path, bool CompletePath);
