# Hybrid.PlayerDemo

独立的 .NET 10 x86 WPF 示例。用 Visual Studio 打开 `Hybrid.PlayerDemo.csproj`，以 **x86** 构建并运行。不需要修改仓库的解决方案。框架依赖的运行需要 **x86 .NET 10 Desktop Runtime**；建议在支持 D3D11VA 的 64 位 Windows 上运行。

构建和发布时，默认下载固定版本的 x86 DLL，并复制到应用旁的 `ffmpeg/`；也可按 [FFmpeg 原生依赖说明](../FFmpeg/Native/README.md)在 `../FFmpeg/Native/win-x86/` 提供本地 DLL。Demo 直接使用 `FFmpegPlayerControl` 的暂停、继续、定位、进度、音量和静音接口。`win-x86` Release 构建已通过；FFmpeg 播放的已知问题见 [FFmpeg 状态](../FFmpeg/README.md#已知问题与待验收)，混合后端仍需按下表验收。

## 行为

- **Automatic (MF first)**：每次打开新文件都先试 MF。同步后端异常、异步 `Failed` 或 MF 的 `VideoFirstFrameTimedOut` 都可以触发一次 FFmpeg 回退。回退前会释放 MF；若释放失败，则不启动第二个后端。MF 库自身的内部打开策略保持不变。
- **Media Foundation only / FFmpeg only**：不跨后端回退。更改模式或按 Stop 会取消当前打开/播放并释放它；自然结束后可用 Play 重播当前后端。
- 回退沿用播放/暂停意图、音量和静音，并尝试恢复最近一次有效的 MF 位置（若 FFmpeg 明确不支持定位，则显示提示并继续）。实际能力取决于媒体和后端。MF 的 `MediaOpened` 只表示打开成功；不报告首帧成功。FFmpeg 的首帧状态来自 `FirstFramePresented`。

## 手动验收

准备一份可被两个后端播放、带 AAC 音轨且时长足够的 H.264 MP4、一份坏文件，以及一份较大的或打开较慢的视频。触发故障相关用例也可以在调试器中使用现有的后端失败路径，不需要改动项目文件。

| 场景 | 操作与预期 |
| --- | --- |
| 自动正常播放 | 打开 MP4。状态一直为 Media Foundation，音画可播，不出现回退信息。 |
| MF only | 播放有效文件，测试暂停、继续、拖动和点击进度条、调音量和静音；再打开坏文件，显示 MF 错误，不启动 FFmpeg。 |
| FFmpeg only | 打开 MP4，验证首帧、已支持的定位/暂停/音频功能及自然结束后的重播。关闭程序后临时移走输出 `ffmpeg/` 中的 DLL，重跑并打开 MP4，应显示 FFmpeg 错误，不启动 MF。 |
| 同步错误回退 | 自动模式下，用能在 MF 调用中同步抛出后端异常、但 FFmpeg 能播放的环境或调试故障。应只切换一次；FFmpeg 首帧出现，MF 不再播放。 |
| 异步错误回退 | 自动模式下，让 MF 在已推进一段时间后发出 `Failed`，或复现有视频轨时真实的首帧超时。重复测试播放与暂停意图；确认不同时听到两个后端，位置尽量接近故障前，音量和静音不变。仅音频正常播放不应因没有视频首帧回退。 |
| 双后端均失败 | 自动模式下打开坏文件，等待 MF 跑完内部打开策略。确认只转到 FFmpeg 一次，最终保留 MF 回退原因与 FFmpeg 错误，无循环重试。 |
| 过期事件 | 在打开尚未完成时快速执行 Stop、换文件、换模式或关窗；另在回退排队期间重复。旧事件不得覆盖新会话、启动旧文件或恢复声音。 |
