namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>借用播放窗口的单媒体源会话，在创建 STA 上操作和释放。</summary>
public interface IMediaSession : IDisposable
{
    event EventHandler? Opened;
    event EventHandler? Ended;
    event EventHandler<Exception>? Failed;
    event EventHandler<Exception>? Warning;

    TimeSpan Position { get; }
    TimeSpan? Duration { get; }
    double Volume { get; set; }
    bool IsMuted { get; set; }
    double PlaybackRate { get; set; }

    /// <summary>启动异步加载，每个会话只能打开一次。</summary>
    void Open(string source);

    /// <summary>开始或继续播放。</summary>
    void Play();

    /// <summary>暂停播放。</summary>
    void Pause();

    /// <summary>跳转到指定时间。</summary>
    void Seek(TimeSpan position);

    /// <summary>按窗口客户区物理像素更新视频显示。</summary>
    void Resize(int width, int height);
}
