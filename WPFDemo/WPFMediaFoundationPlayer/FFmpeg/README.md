# FFmpeg x86 播放器

- `FFmpeg.Core`：解码本地 H.264 MP4；支持 AAC 音轨并通过 WASAPI 播放。
- `FFmpeg.Wpf`：优先使用 D3D11VA 和 D3D11 交换链。驱动未提供兼容的 H.264/NV12 profile，或硬件路径启动、解码、呈现失败时，使用 FFmpeg 软件解码并显示到 WPF 图像。
- `FFmpeg.PlayerDemo`：独立的 x86 WPF 播放器，面向能运行 x86 应用并受 .NET 10 支持的 Windows；本次仅实测了一个 x64 Windows 11 沙箱构建（NT 10.0.26340）。窗口和工具栏 XAML 从 `MediaFoundation.PlayerDemo` 使用的 UI 复制到本项目，不引用其 UI 程序集。支持打开或拖入 MP4、暂停、继续、停止、定位、音量、静音、循环、全屏、0.5×/1×/1.5×/2× 倍速、外部 SRT 字幕和本地诊断。非 1× 倍速会改变音高。混合后端示例见 [Hybrid.PlayerDemo](../Hybrid.PlayerDemo/README.md)。

构建或发布 `FFmpeg.PlayerDemo.csproj` 时，默认下载固定版本的 Win32 共享库；也可按 [Native/README.md](Native/README.md) 准备本地 DLL。软件回退还需要 `swscale-8.dll`。从解决方案构建时选 `x86`。启动后可选择 `Video/视频.mp4`，也可将本地 MP4 路径作为启动参数。

启动时将 `--ui-language=zh-Hans` 放在可选 MP4 路径之前，可仅为本次启动使用简体中文界面。无该参数时跟随 Windows 的 UI 语言；不保存偏好，也不更改系统设置。系统文件对话框的通用文字和 FFmpeg 的底层诊断仍使用各自的语言。

## 验证

[最终单文件发布复测与复现步骤](ReleaseQA.md)包含简中界面、窄窗口键盘焦点、交互回归及短片音画同步测量。

用 `FFmpeg.PlayerDemo.exe --probe <MP4路径>` 验证首帧。发布时可指定 `-p:IncludeSelfTestMedia=true` 携带仓库样片，然后只传 `--probe`。成功时 `probe-result.txt` 标明 `D3D11VA` 或 `software`，退出码为 0；失败或未提交首帧返回 1。探针不检查屏幕像素、持续播放或声音。

当前 Windows 实机（沙箱）的 VMware SVGA 3D 驱动未暴露 FFmpeg 7.1 支持的 H.264 硬解 profile。软件回退通过首帧和持续播放测试；实机界面测试覆盖播放、暂停、定位、停止重播、倍速、全屏、最小窗口宽度、SRT 显示与偏移、本地诊断写入和隐私检查。WASAPI 回环在四档倍速均捕获到音频。混合后端仍需按[手动验收表](../Hybrid.PlayerDemo/README.md#手动验收)验证 MF 回退和状态恢复。

## 托管异常与反馈

播放器启动时就在 `%LOCALAPPDATA%\FFmpeg.PlayerDemo` 创建独立的会话日志，文件名含 UTC 时间、进程 ID 和 GUID，并持续记录，无需点击反馈才生成。「一键反馈」刷新日志并在资源管理器中选中当前文件；重启后可通过「更多 → 打开日志文件夹」找到故障会话。

日志记录应用及运行时版本、播放操作、带脱敏的异常消息和堆栈、媒体元数据、打开和探测阶段、音视频流、呈现模式、音频输出及必要的原生错误码。不记录字幕正文。磁盘不可写时，持久化日志只能尽力而为。原生进程崩溃与操作系统强制终止不保证留下最后一条记录，也不能仅凭日志替代崩溃转储。

## 已知问题与待验收

- **原生 DLL 体积偏大**：默认预编译包的 7 个 DLL 合计约 121 MB；后续可按 [最小 LGPL 构建方案](Native/README.md#从官方源码交叉编译最小-lgpl-方案) 裁剪，并重新验证软件和硬件路径。若裁剪包保留软件回退，需同时启用 `swscale`。
- **硬解成功路径未验收**：需要驱动提供兼容的 H.264 D3D11VA profile 才能验证 GPU 首帧及持续播放。当前实机验证的是软件回退而不是硬解通过。
- **与参考播放器的差异**：仅支持本地 H.264/AAC MP4 和外部 SRT；不支持内嵌字幕轨、其他字幕格式或 MF 专用呈现模式。外部字幕和反馈文件对话框已测试；短片同步测量不代表实机扬声器和显示器的端到端精度，也未验证像素级视觉一致性。
