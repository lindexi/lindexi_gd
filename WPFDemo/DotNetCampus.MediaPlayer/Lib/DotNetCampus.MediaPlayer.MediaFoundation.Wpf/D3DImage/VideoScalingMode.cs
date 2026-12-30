namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf;

/// <summary>视频呈现纹理的尺寸模式。</summary>
public enum VideoScalingMode
{
    /// <summary>使用视频原始尺寸。</summary>
    NativeSize,

    /// <summary>按显示区域的物理像素等比缩放。</summary>
    PresentationSize
}
