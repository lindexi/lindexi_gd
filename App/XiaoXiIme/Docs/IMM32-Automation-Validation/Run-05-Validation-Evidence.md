# 2026-10-13 run-05 最终归档（历史批次结论）

该批归档优先于 run-02 和早期自动化开发轮次的“未执行”“待真实验收”“停止产品修改”等状态。归档时仅读取已有证据和修改文档，没有修改业务/测试代码、构建、发布或重跑测试。历史托管 136/136、18/18、41/41 和旧 `retest.json` 不属于 run-05；旧报告未找到不表示 run-05 没有业务证据。[run-02](./Run-02-Validation-Evidence.md) 的两项 PASS 和多 HIMC FAIL（exit 14）保留为历史，原始报告未收录在仓库，run-05 归档时未重新读取它。相关修复见[多 HIMC 切换丢失组合](./Multi-HIMC-Composition-Lost.md)和[生命周期诊断异常](./Lifecycle-Diagnostics-Exceptions.md)。

## 原始文件逐场景核验

原始验证材料未收录。历史运行环境为 Windows 10.0.26200 x64 管理员会话，UTC 08:23:46–08:24:04，exitCode=0、timedOut=false、skip-tsf。三个场景均有独立 PASS，不仅依据整体退出码。

| 场景 | 实际核验结果 |
| --- | --- |
| `xx` → “小希” | `PASS real-ime-keystroke-commit`；真实 SendInput，HIMC=0x13D0497，精确上屏及稳定观察通过。 |
| 单 HIMC 取消/重组/提交 | `PASS real-ime-composition-lifecycle`；HIMC=0x13F0497、session=himc:13f0497，START=2、END=2、Results=[你]，Updates=[(n,n,1),(ni,ni,2),(n,n,1),(ni,ni,2)]，CallbackError 为空。 |
| 双 EDIT/多 HIMC 交错与回切 | `PASS real-ime-multi-himc-isolation`；第一 EDIT=0x2A0444/HIMC=0xE9057D/session=himc:e9057d；第二 EDIT=0x4304A4/HIMC=0x2600343/session=himc:2600343。第二 Escape 取消后重组提交，回切第一保留 `ni` 并提交；两处各精确上屏一次“你”，未跳过焦点切换。 |

第一次失活前后，第一 EDIT 的 `n`/`ni` 组合长度和缓存读音长度均保持；第二 EDIT 按 Escape 清空 Host 组合，回切第一 EDIT 时组合长度仍为 2；deselect 仍执行 Escape/ResetSession。暂时失活保留不等于永久保留逻辑会话。

ProjectTermSmoke 退出码为 0，`ime-set-active-preserve:fullPinyin:xiaoxiaimuyi` 精确提交一次 `xiaoxiaimuyi`。这是模块合同冒烟，不是额外真实目标应用矩阵。

## 实际负载、身份与清理

- 实际加载系统目录中的 x64 `XIAOXIIME.IME`，LoadedByImmBeforeProbe=True，SHA256=`D52ABB2B687193624FEB433764B433E3F25453705A5D4B194843EC18EDC0C274`，不是仅以待安装源文件推断系统负载。
- 同一 SHA 对应 run-05 的 x64 发布产物（4,695,552 字节），不是 run-02 的产物。
- 当时找到最终源码 SHA 清单；归档未重算全部源码/负载哈希，不能据此宣称现状均已重新验签。最终 schemaVersion=3 payload 含 x86/x64 native、CLI、Host、tests、UI 等文件清单；TSF 随负载存在不表示已验收。
- 外部 Host 报告 fullPinyin、IsUsingFallbackDictionary=false；真实场景要求无 load error。FirstDestroyed=True、SecondDestroyed=True、SecondEDITDestroyed=True；cleanup Succeeded=true/exitCode=0，E0200804、System32/SysWOW64 IME 删除，PendingDeletePaths/RetiredFilePaths 均空、RebootRequired=false。不能外推完整 Host 停止、升级或用户数据策略矩阵。

## 测试记录与证据边界

- 最后一次专用生命周期日志已回读，[筛选测试](./Lifecycle-Diagnostics-Exceptions.md) 15/15 通过，归档未重跑。
- 上一轮摘要：诊断异常回归 8/8、模块 148/148、Integration 57/57、Release 0 警告/0 错误；x86 AOT 既有 5 条 IL2026、1 条 IL3053。8 例定义已核对，但未取得这些摘要对应的独立原始测试/构建/发布日志，不能将计数写成原始日志复核结果，也不能将 Release 零警告外推到 x86 AOT。
- 归档时未找到 TRX 或覆盖率报告。
- 三个既有 x64 Win32 EDIT 场景完成，不关闭 G04/G05/G14 完整矩阵，详见[发布验收矩阵缺口](./Release-Validation-Gaps.md)。
