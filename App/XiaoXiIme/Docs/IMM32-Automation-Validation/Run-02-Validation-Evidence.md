# 2026-10-13 run-02：Unicode 修复后的真实复验（历史批次）

本批验证了 [Unicode 组合串长度修复](./Unicode-Composition-Length.md)，但[多 HIMC 组合保留](./Multi-HIMC-Composition-Lost.md)失败。后续结果见 [run-05](./Run-05-Validation-Evidence.md)，不能反写本轮结果。

## 工具测试、构建及发布

- composition 布局测试 1/1（9 ms），新增 Unicode 参数测试 3/3，模块扩展前 136/136、最终 139/139（595 ms），均 PASS。
- ImeHostIpcIntegrationTests + ProductionDictionaryKeystrokeTests：41/41 PASS（24 s）。
- 全 `XiaoXiIme.slnx` Release 构建 PASS：0 警告、0 错误（2.80 s）。
- Native AOT IME win-x64/win-x86、self-contained x64 SandboxRunner/IntegrationTestHost 发布成功；CLI/Host/UI/工具和词库沿用既有完整布局，非全量重建。未生成 TRX 或覆盖率。

源码和发布身份由当时的 Stage 哈希任务固定并归档。x64 IME 源及安装诊断匹配 SHA-256 `D4AEF9B2333D6823226EE6DB7DF516B453845370216CD5585A12C1BD349E1377`；x86 和其余负载身份在未收录于仓库的原始清单中。

## 真实业务结果与清理

Windows 10.0.26200 x64 管理员任务 `50efb4d26a404e90aa8291f8f2573e8d`，UTC 06:37:04–06:37:19。payload-build 成功；安装布局 E0200804，同时部署 System32 x64 和 SysWOW64 x86；外部 Host fullPinyin，无 fallback/load error。integration-run exit=14、timedOut=false，由多 HIMC 失败导致，不是整体 PASS。

| 场景 | 结果 |
| --- | --- |
| `xx` → “小希” | PASS `real-ime-keystroke-commit`；真实 SendInput、稳定期及精确上屏断言通过，HIMC `0x20301A1`。 |
| 单 HIMC `n/i → Escape → n/i → Space` | PASS `real-ime-composition-lifecycle`；HIMC `0x20401A1`、Host session `himc:20401a1`；START=2、END=2、Results=[你]、Updates=[(n,n,1),(ni,ni,2),(n,n,1),(ni,ni,2)]，无 CallbackError。 |
| 双 EDIT/多 HIMC | FAIL；第一 `n`、第二 `n` 后第一组合不再保留。第一观察器 START=1、END=0、Results=[]、Updates=[(n,n,1)]，无 CallbackError。后续步骤未执行。 |

原始清理 FirstDestroyed=True、SecondDestroyed=True、SecondEDITDestroyed=True；安装布局和两个系统 IME 文件已删除，PendingDeletePaths/RetiredFilePaths 均空、RebootRequired=false。未验证完整 Host 停止/用户数据保留矩阵；销毁成功不弥补失败路径身份轨迹缺口。

原始归档包含集成报告、负载和两个阶段 stdout/stderr/execution；摘要由原始 JSON 展开，并非人工重建轨迹。本仓库未收录归档原件。辅助读取曾遇[上传超时](./Sandbox-Payload-Upload-Timeout.md)。

本轮结束时无未编译产品改动；托管修复已构建测试、双架构 IME 已发布，但只验证了 x64 真实单 HIMC 生命周期。多 HIMC 产品修复尚未实施，G04 失败未闭环；G05 仅为本 x64 EDIT 场景通过，不关闭 G04/G05 全矩阵或 G14。x86 真实目标与真实 result-reading/surrogate 矩阵未验证。
