# IMM32 自动化增量验证记录

原报告已按问题拆分至 `Docs/IMM32-Automation-Validation/`。同一问题的复现、修复和历次验证集中记录；跨问题的测试计数、批次身份和清理信息单独归档。

## 问题索引

| 问题 | 原报告记录的状态 |
| --- | --- |
| [第三方课件编辑器退出文字编辑后候选窗仍可见](./IMM32-Automation-Validation/Courseware-Editor-Candidate-Stays-Visible.md) | 候选窗行为未改；焦点诊断版本因启动崩溃已回滚，待修复后重新取证。 |
| [WPF 一次选词重复上屏](./IMM32-Automation-Validation/Wpf-Duplicate-Commit.md) | 已修复，最终 x86 产物通过两种控件的定向实测。 |
| [`-` / `=` 候选翻页按键路由](./IMM32-Automation-Validation/Candidate-Paging-Keys.md) | 已修复，保留托管回归；该轮未重做 VM 交互实测。 |
| [自然码 `dd` 双声母回退](./IMM32-Automation-Validation/Natural-Code-DD-Fallback.md) | 保留既有回退和托管覆盖；该轮未重做真实窗口取词实测。 |
| [自然码 `op` 无候选](./IMM32-Automation-Validation/Natural-Code-OP-No-Candidates.md) | 已记录，暂不修复；需先明确零声母简拼规则。 |
| [关闭关于后，真实 EDIT 未恢复稳定焦点与 HIMC](./IMM32-Automation-Validation/Product-UI-Focus-And-HIMC.md) | 修正了测试上下文；遗留 `.stop` 干扰了复验，产品焦点结论仍未确认。 |
| [IMM 沙箱负载上传超时](./IMM32-Automation-Validation/Sandbox-Payload-Upload-Timeout.md) | product-ui 后续 IMM 验证未启动；历史辅助证据读取缩小负载后成功。 |
| [G02 候选窗口锚定](./IMM32-Automation-Validation/Candidate-Window-Anchoring-G02.md) | 96 DPI 限定批次通过；G02 及 G03 的完整验收仍未完成。 |
| [多 HIMC 切换焦点时丢失第一路组合](./IMM32-Automation-Validation/Multi-HIMC-Composition-Lost.md) | 已修复；run-05 的 x64 双 EDIT 场景通过。 |
| [Unicode 组合串的长度单位错误](./IMM32-Automation-Validation/Unicode-Composition-Length.md) | 已修复；真实单 HIMC 回归通过，补充字符等系统矩阵仍未验收。 |
| [可选生命周期诊断异常逃逸导出](./IMM32-Automation-Validation/Lifecycle-Diagnostics-Exceptions.md) | 已修复预期异常的边界，记录了定向测试范围和未覆盖项。 |
| [IMM32 发布验收矩阵缺口](./IMM32-Automation-Validation/Release-Validation-Gaps.md) | 限定批次的通过不关闭 G04/G05/G14 完整矩阵。 |

## 共用验证证据

- [翻页、自然码与 WPF 托管回归计数](./IMM32-Automation-Validation/Managed-Regression-Batch.md)
- [G02 第二轮证据回读](./IMM32-Automation-Validation/G02-Validation-Evidence.md)
- [run-02 Unicode 修复后的真实复验](./IMM32-Automation-Validation/Run-02-Validation-Evidence.md)
- [run-05 最终归档](./IMM32-Automation-Validation/Run-05-Validation-Evidence.md)

各记录中的结论仅适用于相应批次，基础设施探针不证明输入法功能。部分原始证据未收录在仓库，具体缺项见各批次记录。拆分文档未重新执行验证。

## 2026-10-13 run-05 最终归档（历史批次结论）

本节保留原报告的链接入口。实际加载身份、三项 x64 Win32 EDIT 结果及清理证据见 [run-05 最终归档](./IMM32-Automation-Validation/Run-05-Validation-Evidence.md)。
