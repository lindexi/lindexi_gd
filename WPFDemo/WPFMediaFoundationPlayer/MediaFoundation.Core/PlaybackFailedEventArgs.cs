namespace MediaFoundation.Core;

/// <summary>媒体管线异步失败的详细信息。</summary>
public sealed class PlaybackFailedEventArgs : EventArgs
{
    /// <summary>创建失败通知。</summary>
    public PlaybackFailedEventArgs(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    internal PlaybackFailedEventArgs(Exception error, bool mediaItemCreated) : this(error)
    {
        MediaItemCreated = mediaItemCreated;
    }

    /// <summary>失败前 MFPlay 已成功创建媒体项，但不代表音视频输出已接通。</summary>
    public bool MediaItemCreated { get; }

    /// <summary>原始错误，原生失败保留 HRESULT。</summary>
    public Exception Error { get; }
}