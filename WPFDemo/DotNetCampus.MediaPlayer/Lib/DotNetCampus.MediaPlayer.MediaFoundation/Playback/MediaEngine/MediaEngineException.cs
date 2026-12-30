using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>保留 MF_MEDIA_ENGINE_EVENT_ERROR 的媒体错误码与原始 HRESULT。</summary>
public sealed class MediaEngineException : COMException
{
    internal MediaEngineException(uint mediaErrorCode, int hResult)
        : base($"MF_MEDIA_ENGINE_EVENT_ERROR: {mediaErrorCode}, 0x{hResult:X8}", hResult)
    {
        MediaErrorCode = mediaErrorCode;
    }

    public uint MediaErrorCode { get; }
    public bool IsAborted => MediaErrorCode == 1;
}
