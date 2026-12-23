namespace DllNotificationDemo.Interop;

internal unsafe struct NativeNotification
{
    internal const int PathCapacity = 4096;
    internal const int NameCapacity = 260;

    internal nint Address;
    internal uint Reason;
    internal uint Size;
    internal int PathLength;
    internal int NameLength;
    internal int CompletePath;
    internal fixed char Path[PathCapacity];
    internal fixed char Name[NameCapacity];
}
