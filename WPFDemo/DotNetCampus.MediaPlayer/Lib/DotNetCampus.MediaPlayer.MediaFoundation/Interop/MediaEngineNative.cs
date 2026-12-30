using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Interop;

internal static class MediaEngineNative
{
    private static readonly Guid FactoryId = new("B44392DA-499B-446B-A4CB-005FEAD0E6D5");
    private static readonly Guid PlaybackHwnd = new("D988879B-67C9-4D92-BAA7-6EADD446039D");
    private static readonly Guid Callback = new("C60381B8-83A4-41F8-A3D0-DE05076849A9");
    private static readonly Guid DxgiManager = new("065702DA-1094-486D-8617-EE7CC4EE4648");
    private static readonly Guid VideoOutputFormat = new("5066893C-8CF9-42BC-8B8A-472212E52726");
    private const uint B8G8R8A8Unorm = 87;

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IMFDXGIDeviceManager manager);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int MFStartup(uint version = 0x00020070, uint flags = 0);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateAttributes(out IMFAttributes attributes, uint capacity);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance
        (in Guid classId, nint outer, uint context, in Guid iid, out IMFMediaEngineClassFactory factory);

    private static void SetUnknownAndRelease(IMFAttributes attributes, Guid key, nint pointer)
    {
        try
        {
            Check(attributes.SetUnknown(key, pointer), nameof(IMFAttributes.SetUnknown));
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static void ConfigureFrameServer(IMFAttributes attributes, nint device)
    {
        Check(MFCreateDXGIDeviceManager(out var token, out var manager), nameof(MFCreateDXGIDeviceManager));
        try
        {
            Check(manager.ResetDevice(device, token), nameof(IMFDXGIDeviceManager.ResetDevice));
            SetUnknownAndRelease(attributes, DxgiManager, Marshal.GetIUnknownForObject(manager));
            Check(attributes.SetUINT32(VideoOutputFormat, B8G8R8A8Unorm), nameof(IMFAttributes.SetUINT32));
        }
        finally
        {
            // SetUnknown 成功后属性存储持有独立引用，宿主的设备指针不归会话释放。
            Marshal.ReleaseComObject(manager);
        }
    }

    internal static IMFMediaEngine Create(nint hwnd, nint d3d11Device, IMFMediaEngineNotify notify)
    {
        Check(MFCreateAttributes(out var attributes, d3d11Device == 0 ? 2u : 3u), nameof(MFCreateAttributes));
        try
        {
            if (d3d11Device == 0)
            {
                Check(attributes.SetUINT64(PlaybackHwnd, (nuint)hwnd), nameof(attributes.SetUINT64));
            }
            else
            {
                ConfigureFrameServer(attributes, d3d11Device);
            }

            SetUnknownAndRelease
                (attributes, Callback, Marshal.GetComInterfaceForObject(notify, typeof(IMFMediaEngineNotify)));
            Check
            (
                CoCreateInstance(FactoryId, 0, 1, typeof(IMFMediaEngineClassFactory).GUID, out var factory),
                nameof(CoCreateInstance)
            );
            try
            {
                Check(factory.CreateInstance(0, attributes, out var engine), nameof(factory.CreateInstance));
                return engine;
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(attributes);
        }
    }

    internal static void Check(int hr, string operation)
    {
        if (hr < 0)
        {
            throw new COMException($"{operation}: 0x{hr:X8}", hr);
        }
    }
}

[ComVisible(true), Guid("FEE7C112-E776-42B5-9BBF-0048524E2BD5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFMediaEngineNotify
{
    [PreserveSig]
    int EventNotify(uint code, nuint param1, uint param2);
}

[ComImport, Guid("4D645ACE-26AA-4688-9BE1-DF3516990B93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngineClassFactory
{
    [PreserveSig]
    int CreateInstance(uint flags, IMFAttributes attributes, out IMFMediaEngine engine);
}

// ComImport 按 SDK 虚表顺序声明；未用方法的指针参数保留为 nint。
[ComImport, Guid("EB533D5D-2DB6-40F8-97A9-494692014F07"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFDXGIDeviceManager
{
    void CloseDeviceHandle(nint handle);
    void GetVideoService(nint handle, in Guid iid, out nint service);
    void LockDevice(nint handle, in Guid iid, out nint device, int block);
    void OpenDeviceHandle(out nint handle);

    [PreserveSig]
    int ResetDevice(nint device, uint resetToken);
}

[ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    void GetItem(nint key, nint value);
    void GetItemType(nint key, nint type);
    void CompareItem(nint key, nint value, nint result);
    void Compare(nint other, int match, nint result);
    void GetUINT32(nint key, nint value);
    void GetUINT64(nint key, nint value);
    void GetDouble(nint key, nint value);
    void GetGUID(nint key, nint value);
    void GetStringLength(nint key, nint length);
    void GetString(nint key, nint buffer, uint size, nint length);
    void GetAllocatedString(nint key, nint buffer, nint length);
    void GetBlobSize(nint key, nint size);
    void GetBlob(nint key, nint buffer, uint size, nint length);
    void GetAllocatedBlob(nint key, nint buffer, nint size);
    void GetUnknown(nint key, nint iid, nint value);
    void SetItem(nint key, nint value);
    void DeleteItem(nint key);
    void DeleteAllItems();

    [PreserveSig]
    int SetUINT32(in Guid key, uint value);

    [PreserveSig]
    int SetUINT64(in Guid key, ulong value);

    void SetDouble(nint key, double value);
    void SetGUID(nint key, nint value);
    void SetString(nint key, nint value);
    void SetBlob(nint key, nint buffer, uint size);

    [PreserveSig]
    int SetUnknown(in Guid key, nint value);
}

[ComImport, Guid("98A1B0BB-03EB-4935-AE7C-93C1FA0E1C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaEngine
{
    void GetError(nint error);
    void SetErrorCode(int code);
    void SetSourceElements(nint elements);

    [PreserveSig]
    int SetSource([MarshalAs(UnmanagedType.BStr)] string url);

    void GetCurrentSource(nint url);

    [PreserveSig]
    ushort GetNetworkState();

    [PreserveSig]
    int GetPreload();

    void SetPreload(int preload);
    void GetBuffered(nint ranges);

    [PreserveSig]
    int Load();

    void CanPlayType(nint type, nint result);

    [PreserveSig]
    ushort GetReadyState();

    [PreserveSig]
    int IsSeeking();

    [PreserveSig]
    double GetCurrentTime();

    [PreserveSig]
    int SetCurrentTime(double seconds);

    [PreserveSig]
    double GetStartTime();

    [PreserveSig]
    double GetDuration();

    [PreserveSig]
    int IsPaused();

    [PreserveSig]
    double GetDefaultPlaybackRate();

    void SetDefaultPlaybackRate(double rate);

    [PreserveSig]
    double GetPlaybackRate();

    [PreserveSig]
    int SetPlaybackRate(double rate);

    void GetPlayed(nint ranges);
    void GetSeekable(nint ranges);

    [PreserveSig]
    int IsEnded();

    [PreserveSig]
    int GetAutoPlay();

    void SetAutoPlay(int value);

    [PreserveSig]
    int GetLoop();

    void SetLoop(int value);

    [PreserveSig]
    int Play();

    [PreserveSig]
    int Pause();

    [PreserveSig]
    int GetMuted();

    [PreserveSig]
    int SetMuted(int muted);

    [PreserveSig]
    double GetVolume();

    [PreserveSig]
    int SetVolume(double volume);

    [PreserveSig]
    int HasVideo();

    [PreserveSig]
    int HasAudio();

    [PreserveSig]
    int GetNativeVideoSize(out uint width, out uint height);

    void GetVideoAspectRatio(nint width, nint height);

    [PreserveSig]
    int Shutdown();

    [PreserveSig]
    int TransferVideoFrame(nint texture, nint source, in VideoRect destination, nint border);

    [PreserveSig]
    int OnVideoStreamTick(out long presentationTime);
}

internal static class MediaEngineVideo
{
    private static readonly Guid EngineEx = new("83015EAD-B1E6-40D0-A98A-37145FFE1AD1");

    // mfmediaengine.h：IUnknown 3 槽，IMFMediaEngine 42 槽，接着是 SetSourceFromByteStream、GetStatistics、UpdateVideoStream。
    private const int FirstExtendedSlot = 3 + 42;

    private delegate int SetSourceFromByteStream(nint engine, nint stream, [MarshalAs(UnmanagedType.BStr)] string url);

    private delegate int UpdateVideoStream(nint engine, nint source, in VideoRect destination, nint border);

    [DllImport("mfplat.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MFCreateFile(int accessMode, int openMode, uint flags, string path, out nint stream);

    internal static void OpenFileStream(IMFMediaEngine engine, string path)
    {
        const int read = 1;
        const int failIfNotExist = 0;
        MediaEngineNative.Check(MFCreateFile(read, failIfNotExist, 0, path, out var stream), nameof(MFCreateFile));
        try
        {
            var extended = QueryEngineEx(engine);
            try
            {
                var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(extended), FirstExtendedSlot * IntPtr.Size);
                var setSource = Marshal.GetDelegateForFunctionPointer<SetSourceFromByteStream>(address);
                MediaEngineNative.Check(setSource(extended, stream, path), nameof(SetSourceFromByteStream));
            }
            finally
            {
                Marshal.Release(extended);
            }
        }
        finally
        {
            // 只释放 MFCreateFile 返回的引用，不关闭引擎正在异步读取的流。
            Marshal.Release(stream);
        }
    }

    internal static void Resize(IMFMediaEngine engine, VideoRect destination)
    {
        var extended = QueryEngineEx(engine);
        try
        {
            var address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(extended), (FirstExtendedSlot + 2) * IntPtr.Size);
            var update = Marshal.GetDelegateForFunctionPointer<UpdateVideoStream>(address);
            MediaEngineNative.Check(update(extended, 0, destination, 0), nameof(UpdateVideoStream));
        }
        finally
        {
            Marshal.Release(extended);
        }
    }

    private static nint QueryEngineEx(IMFMediaEngine engine)
    {
        var unknown = Marshal.GetIUnknownForObject(engine);
        try
        {
            MediaEngineNative.Check
                (Marshal.QueryInterface(unknown, in EngineEx, out var extended), "QueryInterface(IMFMediaEngineEx)");
            return extended;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct VideoRect(int Left, int Top, int Right, int Bottom);
