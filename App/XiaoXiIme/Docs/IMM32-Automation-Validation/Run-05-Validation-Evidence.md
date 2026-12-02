# 2026-10-13 run-05 最终归档（历史批次结论）

该批归档优先于 run-02 和早期自动化开发轮次的“未执行”“待真实验收”“停止产品修改”等状态。归档时仅读取已有证据和修改文档，没有修改业务/测试代码、构建、发布或重跑测试。历史托管 136/136、18/18、41/41 和旧 `retest.json` 不属于 run-05；旧报告未找到不表示 run-05 没有业务证据。[run-02](./Run-02-Validation-Evidence.md) 的两项 PASS 和多 HIMC FAIL（exit 14）保留为历史，原始报告未收录在仓库，run-05 归档时未重新读取它。相关修复见[多 HIMC 切换丢失组合](./Multi-HIMC-Composition-Lost.md)和[生命周期诊断异常](./Lifecycle-Diagnostics-Exceptions.md)。

## 原始文件逐场景核验

原始文件未收录在本仓库。以下为主报告 `integration.json` 第 203–225 行及执行记录的回读摘要：Windows 10.0.26200 x64 管理员任务 `af8a5792d9a7427abdf2b66aa437c0b8`，UTC 08:23:46–08:24:04，exitCode=0、timedOut=false、skip-tsf。三个 PASS 均在主报告第 207 行原始 StandardOutput 中，不仅依据整体退出码。

| 场景 | 实际核验结果 |
| --- | --- |
| `xx` → “小希” | `PASS real-ime-keystroke-commit`；真实 SendInput，HIMC=0x13D0497，精确上屏及稳定观察通过。 |
| 单 HIMC 取消/重组/提交 | `PASS real-ime-composition-lifecycle`；HIMC=0x13F0497、session=himc:13f0497，START=2、END=2、Results=[你]，Updates=[(n,n,1),(ni,ni,2),(n,n,1),(ni,ni,2)]，CallbackError 为空。 |
| 双 EDIT/多 HIMC 交错与回切 | `PASS real-ime-multi-himc-isolation`；第一 EDIT=0x2A0444/HIMC=0xE9057D/session=himc:e9057d；第二 EDIT=0x4304A4/HIMC=0x2600343/session=himc:2600343。第二 Escape 取消后重组提交，回切第一保留 `ni` 并提交；两处各精确上屏一次“你”，未跳过焦点切换。 |

生命周期日志第 15–26 行显示 active=0 前后第一 n/ni 的 IMM 长度和 cached reading 长度均保持；第 27 行第二 Escape 清空 Host 组合；第 30–31 行回切第一仍为长度 2；第 39–43 行 deselect 仍执行 Escape/ResetSession。暂时失活保留不等于永久保留逻辑会话。

ProjectTermSmoke 第 5 行 exitCode=0，第 260–264 行 `ime-set-active-preserve:fullPinyin:xiaoxiaimuyi` expectedText/actual 均为 `xiaoxiaimuyi`、count=1；stdout 为 passed。这是模块合同冒烟，不是额外真实目标应用矩阵。

## 实际负载、身份与清理

- 主报告第 207 行 `loaded-ime-identity`：实际加载 `C:\WINDOWS\system32\XIAOXIIME.IME`，LoadedByImmBeforeProbe=True，SHA256=`D52ABB2B687193624FEB433764B433E3F25453705A5D4B194843EC18EDC0C274`，不是仅以待安装源文件推断系统负载。
- 同一 SHA 对应负载清单第 4460–4462 行 `native/win-x64/ime/XiaoXiIme.ime`（4695552 bytes）及发布 SHA 清单第 1099/1103 行；经清单核对发布来源是 run-05，不是 run-02。
- 当时找到最终源码 SHA 清单；归档未重算全部源码/负载哈希，不能据此宣称现状均已重新验签。最终 schemaVersion=3 payload 含 x86/x64 native、CLI、Host、tests、UI 等文件清单；TSF 随负载存在不表示已验收。
- 外部 Host 报告 fullPinyin、IsUsingFallbackDictionary=false；真实场景要求无 load error。FirstDestroyed=True、SecondDestroyed=True、SecondEDITDestroyed=True；cleanup Succeeded=true/exitCode=0，E0200804、System32/SysWOW64 IME 删除，PendingDeletePaths/RetiredFilePaths 均空、RebootRequired=false。不能外推完整 Host 停止、升级或用户数据策略矩阵。

## 测试记录与证据边界

- 最后一次专用生命周期日志已回读，[筛选测试](./Lifecycle-Diagnostics-Exceptions.md) 15/15 通过，归档未重跑。
- 上一轮摘要：诊断异常回归 8/8、模块 148/148、Integration 57/57、Release 0 警告/0 错误；x86 AOT 既有 5 条 IL2026、1 条 IL3053。8 例定义已核对，但未取得这些摘要对应的独立原始测试/构建/发布日志，不能将计数写成原始日志复核结果，也不能将 Release 零警告外推到 x86 AOT。
- 归档当时包含两阶段 stdout/stderr/execution、主 integration.json、生命周期 log、ProjectTermSmoke result/stdout/stderr、源码/发布 SHA 清单和 payload manifest；evidence-summary 只是辅助展开。当时未找到 TRX 或覆盖率报告。
- 三个既有 x64 Win32 EDIT 场景完成，不关闭 G04/G05/G14 完整矩阵，详见[发布验收矩阵缺口](./Release-Validation-Gaps.md)。
