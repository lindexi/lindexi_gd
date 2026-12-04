# FFmpeg PlayerDemo 单文件发布验收

被测产物：[FFmpeg.PlayerDemo.exe](../../publish/FFmpeg.PlayerDemo.SingleFile/FFmpeg.PlayerDemo.exe)，`win-x86`，114,614,650 字节，SHA-256 `9EE117E34648991AFE0185A1E74716E8CFE858DA0EA93E1A92901AC75CB2EB25`。测试在交互式 Windows 11 x64 沙箱（NT `10.0.26340.0`，1627×918，96 DPI）进行，播放器诊断报告显示进程 X86、.NET 10.0.15、FFmpeg 软件解码 / WPF 图像。发布目录只有 EXE。测试复制该 EXE，校验 SHA-256，并验证窗口 PID 与实际进程映像路径。宿主日志显示使用内置 `fxr`、`hostpolicy` 和自包含启动，在指向不存在目录的 `DOTNET_ROOT` 下仍能向每次新建的目录解包。未执行原生包压缩档哈希检查。

## 最终产物结果

| 场景 | 结果 | 证据目录（相对于 `.coding-agent/FFmpegReleaseQA`） |
| --- | --- | --- |
| 默认语言交互回归 | 通过：真实系统文件对话框取消及选片；35 秒内时钟从 0.510 前进到 35.810 秒，屏幕视频像素变化。WASAPI 回环验证静音输出降至零、取消静音恢复。暂停、定位、继续、倍速选择、全屏及 Esc、UTF-8 SRT 和偏移、循环 / 自然结束状态、诊断、反馈保存及隐私、坏 MP4 恢复均通过。 | `results-final-interactive/evidence` |
| 简体中文 | 通过：沙箱保持 `en-US`，播放器使用 `--ui-language=zh-Hans`。UI Automation 断言实际 WPF 标题、打开按钮、速度选择器、播放进度、坏 MP4 的「播放失败」提示、恢复播放及中文诊断。截图中的中文可读。原生文件对话框仍显示 `Open`，底层 FFmpeg 错误原文仍为英语。 | `results-final-locale/evidence` |
| 最小宽度和键盘焦点 | 通过：实际 WPF 窗口 640×420 DIP（96 DPI）；12 个命名控件均在窗口内。用 Tab 聚焦打开按钮、空格打开原生对话框并选片。Shift+Tab 回到进度条，再用 Tab 返回打开按钮。截图确认蓝色焦点框、工具栏和时间读数无裁切。 | `results-final-narrow/evidence` |
| 短片音画偏移 | 已测量：31 秒、60 fps 的 H.264/AAC MP4；离线解码验证 15 对标记的源偏移约 +0.062 ms。实际播放器在 1× 及暂停定位至 16.5 秒再继续后，各测得 4 对标记。 | `results-final-sync/evidence` |

短片音画结果（WASAPI 回环时钟减桌面闪白时钟，正值表示声音较晚）：

| 条件 | 最小 | 最大 | 平均 | 屏幕采样区间 |
| --- | ---: | ---: | ---: | ---: |
| 1× | −48.1 ms | +30.8 ms | +4.1 ms | 49.7–52.5 ms |
| 定位后 1× | −51.4 ms | +41.8 ms | −3.8 ms | 49.8–69.9 ms |

桌面采样以最后一次黑帧和第一次白帧的区间中点估算亮起时间，误差仅屏幕侧就可达约半个采样区间。WASAPI 两段各记录 1 次不连续标志，无无效端点时间戳。原始数据见 `1x-samples.csv` 和 `after-seek-samples.csv`；此测量不包含显示面板或扬声器传播延迟，不设产品同步合格阈值，也不外推到整片或其他倍速。

最终产物使用现有 QA runner 的 `--endurance`（沙箱超时设为 1000 秒）通过整片连续播放：无暂停、定位或循环，自然到达 `743.760/743.760 s`，从首个前进读数到片尾用时 `743.101 s`。30 张视频区域截图的哈希均不同；默认 WASAPI 回环的 31 个采样区间均有信号，无空区间。之后同一 SHA 的简中场景再次通过；两个播放器进程均退出 0，runner 报告 `RESULT failures=0`。见 `results-final-full-endurance/evidence/qa.log`、截图和宿主跟踪。本轮未修改播放器代码、未重新构建或发布 EXE。

先前执行的 `--120s` 是短测：本次在播放时钟 `125.770/743.760 s` 时因 6 张截图只有 2 种哈希而未通过采样断言，未到达片尾。见 `results-final-endurance/evidence/qa.log`；不将短测结果记为整片通过。

## 复现

1. 如需从源码重新发布，用 `.NET 10 SDK` 发布 `WPFMediaFoundationPlayer/FFmpeg/FFmpeg.PlayerDemo/FFmpeg.PlayerDemo.csproj`，配置 Release、RID `win-x86`、self-contained，输出目录 `publish/FFmpeg.PlayerDemo.SingleFile`。不要启用 `IncludeSelfTestMedia`，确认目录仅有播放器 EXE。若验收新的构建，先独立记录其 SHA-256，再更新 QA runner 中的 `ReleaseHash`。
2. 发布 `.coding-agent/FFmpegReleaseQA/FFmpegReleaseQA.csproj`，配置 Release、RID `win-x64`、self-contained，输出到新的 QA 暂存目录。项目会复制最终 EXE 至 `release/`，并将 `Video/视频.mp4` 带入暂存目录。若执行 `--sync`，发布 runner 时另加 `-p:StageMarkerEncoder=true`；测试编码器只放在 `marker-encoder/`，不进入播放器发布目录。此场景需要可用的 Windows Media Foundation H.264 编码器和默认 WASAPI 输出端点。
3. 在独占交互桌面直接运行暂存目录中的 `FFmpegReleaseQA.exe`。无参数执行交互回归；`--locale`、`--narrow`、`--sync` 分别执行对应场景；`--endurance` 执行整片耐久，再运行简中场景（预留至少 14 分钟）；`--120s` 仅执行约 125 秒的短测，不等到片尾。等待 `RESULT failures=0`，保留 `evidence/qa.log`、宿主跟踪、截图及相关 CSV。测试会使用键盘、剪贴板及默认音频端点；不要在执行期间操作桌面或播放其他声音。

播放器的语言参数（源码核对）：只在第一个参数与 `--ui-language=zh-Hans` 大小写完全匹配时启用。它在创建 WPF 应用前设置当前线程的 `CurrentUICulture`，移除该参数，然后按原规则解析可选 MP4 路径或 `--probe`（可附 MP4 路径）。第一个参数使用同样的 `--ui-language=` 前缀但值不受支持时返回 2。无语言参数时不覆盖 UI culture；组合运行实测的是默认启动和仅带简中参数的启动，其他参数组合未实测。

## 仍待验证

- 真实高 DPI（至少 150% 和 200%）、低分辨率工作区、混合 DPI 跨屏。用独立测试桌面预设缩放，运行 `--narrow`，确认日志中的系统和窗口 DPI 达到目标；检查窗口是否位于工作区、工具栏和时间是否裁切，并对简中界面重复键盘和截图检查。将窗口缩窄并不等于高 DPI 验证；若工作区小于窗口最小宽度 640 DIP，应单列记录。
- 未在 Windows 10、其他 Windows 11 构建、原生 x86 或 ARM64 Windows 上实测；不能从 NT `10.0` 版本号推定通过 Windows 10。自包含启动验证不是无任何已安装 .NET 的干净系统认证。
- 真正的 D3D11VA 硬解、物理设备端到端音画同步、以及其他倍速的同步精度仍未验收。媒体范围仍为本地 H.264/AAC MP4、外部 SRT。
