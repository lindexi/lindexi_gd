# DotNetCampus.MediaPlayer

面向 Windows WPF 应用的音视频播放器库。统一控件默认使用系统的 Media Foundation，遇到无法播放的本地媒体时可自动尝试 FFmpeg。

## 运行播放器

在 Windows 上安装 .NET 10 SDK，打开 `DotNetCampus.MediaPlayer.slnx`，选择启动项目：

- `MediaFoundationDemo`：使用系统解码器，可在 D3DImage、MediaEngine HWND 与 MFPlay HWND 之间切换。
- `FFmpegDemo`：使用 FFmpeg 解码，优先尝试 D3D11 硬件加速。与 `MediaFoundationDemo` 均支持外挂字幕及 MKV、MP4 内嵌文本字幕。
- `WpfDemo`：选择自动模式或指定播放引擎。自动切换时保留播放进度和暂停状态。

使用 FFmpeg 的示例会自动还原对应位数的原生库。

## 在 WPF 应用中引用

1. 在 Visual Studio 中，从 `Lib` 将下表所选项目及其依赖项目添加到应用的解决方案。
2. 在目标框架为 `net10.0-windows` 的 WPF 应用中，右键单击“依赖项”，选择“添加项目引用”，勾选所选入口项目。

| 使用场景 | 引用项目 |
| --- | --- |
| 只使用 Windows 自带的 Media Foundation | `DotNetCampus.MediaPlayer.MediaFoundation.Wpf` |
| 只使用 FFmpeg | `DotNetCampus.MediaPlayer.WpfFFmpeg` |
| 在同一应用中使用两种引擎 | `DotNetCampus.MediaPlayer.Wpf` |
| 将播放器代码编译为单个程序集 | `DotNetCampus.MediaPlayer.AllInOneWpf` |

`AllInOneWpf` 与 `Wpf` 均支持两种引擎，应用只需引用其中一个。使用 FFmpeg 时，应用需提供与进程架构一致的 FFmpeg 7.1 动态库，并在打开媒体前将 `FFmpeg.AutoGen.ffmpeg.RootPath` 指向动态库目录。

## 直接使用 Media Foundation 视图

两个视图都在 `DotNetCampus.MediaPlayer.MediaFoundation.Wpf` 命名空间中。将视图加入可视树，待 `Loaded` 后调用 `Open`，收到 `Opened` 再调用 `Play`。

- `HwndView` 在原生子窗口中呈现视频。`PlaybackEngine` 默认为 `HwndPlaybackEngine.MediaEngine`，设为 `HwndPlaybackEngine.MfPlay` 后从下一次打开开始使用 MFPlay。
- `D3DImageView` 将视频作为 WPF 图像呈现。`ScalingMode` 默认为 `VideoScalingMode.NativeSize`，保留视频原始纹理尺寸；`VideoScalingMode.PresentationSize` 按显示区域的物理像素等比缩放纹理。

## 播放本地文件

使用 `DotNetCampus.MediaPlayer.Wpf` 或 `AllInOneWpf` 时，在窗口的 `Grid` 中添加 `MediaPlayerControl`。以下代码中的 `surface` 是该 `Grid` 的名称。

```csharp
var player = new DotNetCampus.MediaPlayer.Wpf.MediaPlayerControl();
surface.Children.Add(player);
player.Opened += (_, _) => player.Play();
player.Failed += (_, error) => System.Diagnostics.Trace.TraceError(error.ToString());
Closed += (_, _) => player.Dispose();
player.Open(@"D:\视频\示例.mp4");
```

`Pause()` 保留播放位置，`Stop()` 回到起点，`Close()` 关闭当前媒体。`Warning` 表示局部操作失败，播放仍可能继续。
