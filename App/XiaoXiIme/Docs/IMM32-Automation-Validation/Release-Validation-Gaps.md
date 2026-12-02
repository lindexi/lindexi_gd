# IMM32 产品发布验收矩阵缺口

[run-05](./Run-05-Validation-Evidence.md) 完成三个既有 x64 Win32 EDIT 场景，后续 [G02 限定批次](./G02-Validation-Evidence.md) 也仅在限定环境取证。不同应用/版本/控件、x86 实际目标进程、不同线程/进程多会话、真实候选 UI 定位/DPI、补充字符/result-reading/异常 UTF-16、Host/IPC 故障恢复及长时间稳定性仍未由 run-05 覆盖。G04/G05/G14 完整矩阵仍未关闭；14 项发布差距的总数和分类不因此变更。G02/G03 的定位与 DPI 缺口另见[候选窗口锚定](./Candidate-Window-Anchoring-G02.md)。

历史真实验收分派要求使用管理员 Windows 沙箱、完整双架构负载、正式 fullPinyin package 与外部 Host，跳过 TSF，保留报告、消息轨迹、HIMC/会话、模块调用计数和清理结果。先验证 `xx` 和单 HIMC，再验证双 EDIT/不同 HIMC；不能用内存测试代替真实验收。真实目标应用仍需确认应用、版本、控件类型、x86/x64 进程以及可自动化的输入/候选/提交操作，不把已有 EDIT 结果外推为产品级多应用通过。完整全链路、多应用、多会话、组合/取消/提交与架构验收以 [IMM32 交接](../IMM32-Handoff.md)为准。
