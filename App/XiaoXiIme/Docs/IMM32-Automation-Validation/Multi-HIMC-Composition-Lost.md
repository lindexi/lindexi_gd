# 多 HIMC 切换焦点时丢失第一路组合

## 复现、根因与修复

[run-02](./Run-02-Validation-Evidence.md) 中，在两个 EDIT 分别输入 `n` 后，`CheckFirst(n)` 失败（`Program.cs:457/506`）：第一 EDIT 不再保留组合，后续交错、取消、提交步骤未执行。当时静态检查发现 `ImeSetActiveContextManaged(active=0)` 调用 `ApplyControlKey(Escape)` 和 `ResetSession`；该轮缺少两个自建 HIMC/Host 会话身份、失活调用参数及逐条原生消息计数，无法排除其他焦点/关联因素，未修改产品取消策略。

后续确认根因是将 `ImeSetActiveContext(active=0)` 的临时焦点失活误当作 HIMC 逻辑会话结束，主动取消并删除第一会话。修复于 `ImeExports.cs:332–348` 保留组合与 Host 会话；真正取消和清理由 Escape、NotifyIME CPS_CANCEL、ImeSelect(select=0)、ImeDestroy 各自负责，不重建第一组合、不跳过焦点切换或放宽断言。

run-04 的三个场景通过，历史证据摘要第 214、246、279 行分别记录通过结果，安装源 SHA 在摘要第 31 行；已读取的 run-04 展开没有实际加载路径/SHA 闭环，不替代 [run-05](./Run-05-Validation-Evidence.md)。run-05 和 [G02 第二轮](./G02-Validation-Evidence.md) 均记录该 x64 双 EDIT 场景通过；不同应用、不同线程/进程、多架构仍未完成验收。

## 历史自动化覆盖

当时按 [IMM32 交接](../IMM32-Handoff.md) 保留传统 IMM32 主线，不引入 TSF 验收、RIME 或参考项目运行时依赖。已有 `real-ime-composition-lifecycle` 通过真实 `SendInput` 对同一 EDIT/HIMC 执行 `n/i → Escape → n/i → Space`，检查 START/组合/取消/结果/END、正式 fullPinyin package 与外部 Host 会话；该轮未重复实现或修改产品/生成代码，代码存在不等于系统实测完成。

- 内存上下文：扩展 `ImeHostBridgeTests.cs` 及模块测试 README，测试重命名为 `ImeToAsciiEx_WhenSecondHimcCancelsRecomposesAndCommitsThenKeepsFirstSession`。用真实 Host/IPC 与内存 IMM 上下文验证第二 HIMC 取消无结果、清空 Host 会话、重组并提交，同时第一 HIMC 的组合、候选和原 reading 保留。新增断言首次编译遇 CS1061，改用 `CompositionText.Reading`，未改公共模型。定向 1/1（208 ms）、模块 136/136（586 ms）、`ProductionDictionaryKeystrokeTests` 18/18（16 s），均无失败或跳过；IntegrationTestHost Release 0 警告/0 错误（1.36 s）。
- 真实场景代码：在 `tests/XiaoXiIme.IntegrationTestHost/Program.cs` 的单 HIMC 场景之后注册 `real-ime-multi-himc-isolation`。同一窗口创建第二 EDIT、用 `ImmCreateContext` 关联两个不同 HIMC，检查关联身份、打开状态及焦点/HKL。`SendInput` 交错输入第一 `n`、第二 `n`、第一 `i`、第二 `i`；第二 Escape 后 `n/i/Space`，最后第一 Space。检查组合/读音/光标、START/END/result、首候选“你”、外部 Host 会话及稳定期，要求正式 fullPinyin package 无 fallback/load error，两处各上屏一次“你”。恢复先前关联、销毁自建 HIMC 和第二 EDIT，原窗口由既有线程清理；记录两个 EDIT/HIMC/会话、观察器轨迹，并要求至少 9 次 `ImeProcessKey`/`ImeToAsciiEx`。未增加启动器、外部应用依赖或调用路径；IntegrationTests README 和 [交接](../IMM32-Handoff.md)补充了验收边界。
- IPC 合同：`ImeHostIpcIntegrationTests.cs` 新增参数化 2 例，使用逻辑 HIMC 会话 ID 和测试 package，检查第二会话取消后重组、再取消或提交时第一会话保持 `ni`/“你”。定向 2/2（219 ms）；与 `ProductionDictionaryKeystrokeTests` 合计 41/41（52 s）；模块保留既有内存测试，136/136（588 ms），均无失败或跳过。宿主 Release 初次 1.47 s，补齐原生计数断言及关联失败清理保护后 1.52 s，均 0 警告/0 错误。

两轮托管测试目标为 net10.0；宿主产物为 `artifacts/bin/XiaoXiIme.IntegrationTestHost/release/XiaoXiIme.IntegrationTestHost.dll`，测试产物为 `artifacts/bin/XiaoXiIme.ImeModule.Tests/debug/XiaoXiIme.ImeModule.Tests.dll` 和 `artifacts/bin/XiaoXiIme.IntegrationTests/debug/XiaoXiIme.IntegrationTests.dll`。计数来自构建/测试日志摘要，无 TRX 或覆盖率，未运行完整 IntegrationTests、CLI 或解决方案测试。

上述两个历史开发轮次未启动真实宿主或 Windows 沙箱，没有该轮真实 PASS 或证据路径；当时的执行限制不是当前环境结论。旧复测报告仅覆盖 `xx` → “小希”冒烟，不能作为生命周期或多 HIMC 证据。后续已在管理员沙箱按先单 HIMC、再双 HIMC 的顺序验证；多应用及 x86/x64 目标进程矩阵仍需另行确认，不自行指定应用。完整边界见[发布验收矩阵缺口](./Release-Validation-Gaps.md)。
