# DotNetCampus.MediaPlayer

面向 Windows WPF 应用的音视频播放器库，设计上支持 Media Foundation 和 FFmpeg 两种播放引擎。当前版本可引用项目，尚未提供播放 API。

## 在 WPF 应用中引用

1. 在 Visual Studio 中，从 `Lib` 将下表所选项目及其依赖项目添加到应用的解决方案。
2. 在目标框架为 `net10.0-windows` 的 WPF 应用中，右键单击“依赖项”，选择“添加项目引用”，勾选所选入口项目。

| 使用场景 | 引用项目 |
| --- | --- |
| 只使用 Windows 自带的 Media Foundation | `DotNetCampus.MediaPlayer.MediaFoundation.Wpf` |
| 只使用 FFmpeg | `DotNetCampus.MediaPlayer.WpfFFmpeg` |
| 在同一应用中使用两种引擎 | `DotNetCampus.MediaPlayer.Wpf` |
| 将播放器代码编译为单个程序集 | `DotNetCampus.MediaPlayer.AllInOneWpf` |

`AllInOneWpf` 默认不包含 FFmpeg。使用 FFmpeg 时，应用需自行提供相应依赖。
