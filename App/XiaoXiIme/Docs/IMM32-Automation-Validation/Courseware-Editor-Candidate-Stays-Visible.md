# 第三方课件编辑器退出文字编辑后候选窗仍可见

## 已确认的现场现象

输入 `da` 后退出文字编辑，候选窗持续显示。两次只读现场快照（UTC 11:53:37、11:53:47）中，课件编辑器的 Win32 焦点仍为 `0x1065E`。Host 返回的候选锚点也是 `0x1065E`，候选版本均为 86，候选窗可见。这只能说明采样时现有隐藏条件未成立，不能判断之前是否收到过失活或取消通知。Win32 独立 EDIT 场景不是该问题的替代复现。

## 历史部署、启动崩溃与回滚

2026-12-02 已在测试 VM 替换 x86/x64 的应用目录及系统目录副本，四份均通过 SHA-256 核对，旧版本已备份，Host 就绪（自然码双拼）。磁盘部署不代表运行中的课件编辑器已重载。

2026-12-02 12:11:51 UTC，课件编辑器启动崩溃。Windows Application Error 1000 记录故障模块为系统目录中的 `XIAOXIIME.IME`、异常 `0xC0000602`、模块偏移 `0x001F1FAD`。已从本次部署前的备份恢复四份模块并验证 SHA-256，故障版本已保留；Host 就绪。原始部署、回滚和调试材料未收录。在查清崩溃前，不部署该诊断版本。

回滚后的沙箱冷启动已通过：主窗口在约 5 秒时出现，连续 30 秒响应，观察窗口内无匹配崩溃事件。故障版转储经匹配的 x86 私有 PDB 解析：`LdrShutdownThread` → `imm32!ImmDllInitialize` → `ImeSelect` → NativeAOT 反向 P/Invoke 线程附加 → `ThreadStore::AttachCurrentThread` fail-fast。故障发生在进入托管方法体之前。修订版在 x86/x64 发布产物中核验了[线程退出门控](../IMM32-NativeAOT-Thread-Exit-Crash.md)，测试 VM 的四份模块哈希均与该批产物一致。2026-12-03 实际冷启动课件编辑器，约 5 秒出现主窗口，30 秒时仍响应。账号安全弹窗阻止编辑器取得焦点，未发送测试按键；候选、上屏和正常退出仍未验收。

## 重新取证（诊断版本修复后）

新版 IMM32 模块默认记录焦点链路。验证修复版可正常启动后，保存课件并完整重启编辑器，确认新进程加载修复版模块并产生焦点日志，再记录复现时间并保留现场采样。沙箱运行器的 `collect-ime-focus <output-directory>` 拉取日志及轮转副本，`candidate-focus-snapshot <output-directory>` 只读采样窗口与 Host 状态。

按 UTC 时间、PID、HIMC、会话和序号核对 `ime-set-active-context`、`wm-ime-setcontext`、`notify-ime`、`composition-notify-result` 及 `target-*`。`target-ack accepted=True` 说明 Host 接受了目标更新，不代表候选窗已经隐藏。检查 `target-coalesced`、`target-skipped` 与 `dropped`，再判断单条记录缺失的含义。该日志不记录输入文本或候选内容。产品候选行为未改，本问题仍待重新取证。
