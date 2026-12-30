# 构建与测试

在 Windows 上安装 .NET 10 SDK，在解决方案目录执行 `dotnet build DotNetCampus.MediaPlayer.slnx`。SDK 按项目和配置将输出集中到 `artifacts/`。

`MediaFoundation` 独立于 WPF。`MediaFoundation.Wpf` 和 `WpfFFmpeg` 分别封装两种引擎，`Wpf` 引用两者。`AllInOneWpf` 直接编译各模块的 C# 和 WPF 页面，与模块化程序集互斥。构建该项目时设置 `-p:IncludeFFmpeg=true` 纳入 `WpfFFmpeg` 源码，同时以 `-p:FFmpegBindingPath=...` 指定 FFmpeg.AutoGen 7.1.1 托管 DLL 的绝对路径。宿主负责部署绑定程序集及匹配的原生库。

`FFmpegDemo` 和 `WpfDemo` 在 NuGet 还原时自动下载匹配架构的 FFmpeg 7.1 共享库（AnyCPU 默认 x64），构建及发布时将 DLL 和许可证放入应用目录下的 `ffmpeg/`。`MediaFoundationDemo` 只使用系统播放器。

`Tests` 中的模块测试分别引用对应项目，`PlaybackTests` 单独引用 `AllInOneWpf`。本地测试素材放在 `Assets/Video`、`Assets/Audio` 和 `Assets/Subtitles`，新增文件由 Git 忽略。执行 `dotnet run --file Tools/ImportVideo.cs -- "视频文件路径"` 可复制视频到 `Assets/Video`，保留源文件且不覆盖同名文件。没有本地视频时跳过实播测试。

`dotnet run --project Tools/MediaProbe -- "视频文件路径"` 输出容器、流参数和首帧解码结果。探测程序与 FFmpeg 示例采用相同的原生库部署方式。
