# 构建与测试

在 Windows 上安装 .NET 10 SDK，在解决方案目录执行 `dotnet build DotNetCampus.MediaPlayer.slnx`。SDK 按项目和配置将输出集中到 `artifacts/`。

`MediaFoundation` 独立于 WPF。`MediaFoundation.Wpf` 和 `WpfFFmpeg` 分别封装两种引擎，`Wpf` 引用两者。`AllInOneWpf` 直接编译各模块的 C# 和 WPF 页面，与模块化程序集互斥。构建该项目时设置 `-p:IncludeFFmpeg=true` 可纳入 `WpfFFmpeg` 源码并定义 `FEATURE_FFMPEG`，依赖由使用方提供。

`Tests` 中的模块测试分别引用对应项目，`PlaybackTests` 单独引用 `AllInOneWpf`。本地测试素材放在 `Assets/Video`、`Assets/Audio` 和 `Assets/Subtitles`，新增文件由 Git 忽略。
