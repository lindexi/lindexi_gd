# FFmpeg x86 视频原型

- `FFmpeg.Core`：打开本地 MP4，在宿主提供的设备上用 FFmpeg D3D11VA 解码 H.264。只接受 D3D11 硬件帧。
- `FFmpeg.Wpf`：`HwndHost` + D3D11 交换链，用 Video Processor 把 NV12 解码表面转换并呈现；直接创建输入视图失败时，尝试复制一个切片到 GPU 内的 NV12 纹理。没有 CPU 回读或软件解码回退。
- `FFmpeg.PlayerDemo`：独立的 x86 WPF 播放示例。运行在 64 位 Windows 10+ 上，需要支持 H.264 D3D11VA 的显卡驱动。界面提供打开文件；AAC 音频、暂停、继续、进度跳转、音量和静音已在播放控件中实现。带播放工具栏及 MF 自动回退的示例见 [Hybrid.PlayerDemo](../Hybrid.PlayerDemo/README.md)。

构建或发布 `FFmpeg.PlayerDemo.csproj` 时，默认下载固定版本的 Win32 共享库；也可按 [Native/README.md](Native/README.md) 准备本地 DLL。从解决方案构建时选 `x86`。启动 Demo 后可选择 `Video/视频.mp4`，也可以将本地 MP4 的路径作为启动参数。

在有 GPU 的 Windows 机器上，使用 `FFmpeg.PlayerDemo.exe --probe <MP4路径>` 验证。发布时也可指定 `-p:IncludeSelfTestMedia=true` 携带仓库样片，然后只传 `--probe`。程序仅在收到 D3D11VA 帧、成功提交 GPU 转换和呈现命令后写入 `probe-result.txt` 并以 0 退出；打开、解码、呈现失败或没有成功提交首帧时返回 1。不检测屏幕像素。再用交互模式确认实际画面、时序和缩放。

## 已知问题与待验收

- **原生 DLL 体积偏大**：默认预编译包的 7 个 DLL 合计约 121 MB，其中 `avcodec-61.dll` 和 `avformat-61.dll` 合计约 82 MB。本阶段不裁剪；后续可按 [最小 LGPL 构建方案](Native/README.md#从官方源码交叉编译最小-lgpl-方案) 评估体积，并重新验证依赖和播放。
- **Windows 实机（沙箱）硬解首帧验证失败**：修正 Win32 `AVFrame` 声道布局对齐后，独立版 `win-x86` 自包含发布成功。同一仓库样片的 `--probe` 不再在 `av_channel_layout_copy` 触发 `0xC0000005`，但随后 FFmpeg 报告 D3D11VA 初始化失败，探针写出 `FAIL`。这次复测只确认已越过原来的 AAC 崩溃点，不代表声音或视频播放已通过。
- **完整播放验收待完成**：先在当前 Windows 实机上排查 D3D11VA 初始化失败的原因；首帧通过后，确认持续出画、AAC 音频和音画同步，再验证暂停、继续、跳转、音量、静音及自然结束。混合版另按 [手动验收表](../Hybrid.PlayerDemo/README.md#手动验收) 验证 MF 回退和状态恢复。构建通过或首帧探针通过均不能代替完整播放验收。
