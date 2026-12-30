using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Interop;

internal static class MfPlayNative
{
    [DllImport("mfplay.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int MFPCreateMediaPlayer
    (
        string? url, int startPlayback, uint options,
        IMFPMediaPlayerCallback callback, nint hwnd, out IMFPMediaPlayer player
    );

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int PropVariantClear(ref PropVariant value);

    internal enum PlayerEvent
    {
        Play,
        Pause,
        Stop,
        PositionSet,
        RateSet,
        MediaItemCreated,
        MediaItemSet,
        FrameStep,
        MediaItemCleared,
        Mf,
        Error,
        PlaybackEnded,
        AcquireUserCredential
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EventHeader
    {
        internal PlayerEvent Kind;
        internal int Result;
        internal nint Player;
        internal int State;
        internal nint PropertyStore;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MediaItemCreatedEvent
    {
        internal EventHeader Header;
        internal nint Item;
        internal nuint UserData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PropertyKey
    {
        internal Guid Format;
        internal uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Vector
    {
        internal uint Count;
        internal nint Values;
    }

    // PROPVARIANT 的联合体从第 8 字节开始，向量指针按平台对齐。
    [StructLayout(LayoutKind.Explicit)]
    internal struct PropVariant
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal long Ticks;
        [FieldOffset(8)] internal Vector Vector;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(in PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("A714590A-58AF-430A-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFPMediaPlayer
    {
        [PreserveSig]
        int Play();

        [PreserveSig]
        int Pause();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int FrameStep();

        [PreserveSig]
        int SetPosition(in Guid unit, in PropVariant value);

        [PreserveSig]
        int GetPosition(in Guid unit, out PropVariant value);

        [PreserveSig]
        int GetDuration(in Guid unit, out PropVariant value);

        [PreserveSig]
        int SetRate(float rate);

        [PreserveSig]
        int GetRate(out float rate);

        [PreserveSig]
        int GetSupportedRates(int forward, out float slowest, out float fastest);

        [PreserveSig]
        int GetState(out int state);

        [PreserveSig]
        int CreateMediaItemFromURL
            ([MarshalAs(UnmanagedType.LPWStr)] string url, int sync, nuint userData, nint itemOut);

        [PreserveSig]
        int CreateMediaItemFromObject(nint source, int sync, nuint userData, nint itemOut);

        [PreserveSig]
        int SetMediaItem(nint item);

        [PreserveSig]
        int ClearMediaItem();

        [PreserveSig]
        int GetMediaItem(out nint item);

        [PreserveSig]
        int GetVolume(out float volume);

        [PreserveSig]
        int SetVolume(float volume);

        [PreserveSig]
        int GetBalance(out float balance);

        [PreserveSig]
        int SetBalance(float balance);

        [PreserveSig]
        int GetMute(out int muted);

        [PreserveSig]
        int SetMute(int muted);

        [PreserveSig]
        int GetNativeVideoSize(nint size, nint aspectSize);

        [PreserveSig]
        int GetIdealVideoSize(nint min, nint max);

        [PreserveSig]
        int SetVideoSourceRect(nint rect);

        [PreserveSig]
        int GetVideoSourceRect(nint rect);

        [PreserveSig]
        int SetAspectRatioMode(uint mode);

        [PreserveSig]
        int GetAspectRatioMode(out uint mode);

        [PreserveSig]
        int GetVideoWindow(out nint hwnd);

        [PreserveSig]
        int UpdateVideo();

        [PreserveSig]
        int SetBorderColor(uint color);

        [PreserveSig]
        int GetBorderColor(out uint color);

        [PreserveSig]
        int InsertEffect(nint effect, int optional);

        [PreserveSig]
        int RemoveEffect(nint effect);

        [PreserveSig]
        int RemoveAllEffects();

        [PreserveSig]
        int Shutdown();
    }
}

/// <summary>接收 MFPlay 原生事件。</summary>
[ComVisible(true), Guid("766C8FFB-5FDB-4FEA-A28D-B912996F51BD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMFPMediaPlayerCallback
{
    /// <summary>事件指针仅在回调期间有效。</summary>
    [PreserveSig]
    void OnMediaPlayerEvent(nint header);
}
