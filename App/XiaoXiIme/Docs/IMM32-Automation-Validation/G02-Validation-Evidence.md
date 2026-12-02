# G02 第二轮证据回读（历史限定批次）

该轮仅回读原始证据并写入文档，未追加代码、构建或重跑。原始证据未收录在本仓库。Windows x64 管理员任务 `346c21d6abff471f9f4a0d447d4c1cfa`，integration UTC 09:36:45–09:37:03、exit 0、未超时，skip-tsf；以下结论不只依据整体退出码。

- `xx` → “小希” PASS（展开日志 35–36 行）；单 HIMC PASS（72–73 行，START=2/END=2/Results=[你]）；多 HIMC PASS（135–138 行，两处各 Results=[你]、CallbackError 空）。
- [真实候选 UI](./Candidate-Window-Anchoring-G02.md) 五项独立 PASS（112–127 行），DPI=96/scaling=1、候选 HWND=`0x250430`：第一 EDIT rect=(130,204,646,293)，第二=(130,249,646,338)，无键回切=(130,204,646,293)，移动=(260,284,776,373)，工作区边缘=(1404,921,1920,1010)，work=(0,0,1920,1032)。瞬态 match=False 后收敛，未放宽断言。xx 段未记录实际候选矩形/DPI，单 HIMC 只有 96 DPI 锚点，不能冒用多 HIMC 位置数据。
- 系统实际加载 `C:\WINDOWS\system32\XIAOXIIME.IME` SHA-256=`CE79122E014152350ED842094D88367999D9C7E71D932F0E6EA3A20DE6DC31B7`（26/60/97 行），与安装源、manifest 4480–4482 行、publish-sha256 1322/1324 行一致。source-sha256 冻结源码与 publish 的对应身份已核对，未重算当前工作树全部哈希。
- 两个自建 HIMC 及第二 EDIT 销毁均为 True；UI 最终 hidden、主动 Kill 后 Exited=True/ExitCode=-1；cleanup PASS，移除 E0200804 和 System32/SysWOW64 IME，无重启/延迟删除。Host StopExisting 路径已核对，未在清理后全系统枚举进程。ProjectTermSmoke exit 0 且 stdout 明确 passed，不等于其它真实应用矩阵。
- 既有 CandidateAnchorTests 19/19、Integration 76/76 未重跑；阶段一模块 148/148、IPC 27/27 及更旧测试不计作第二轮执行。该轮增量 0 警告/0 错误，不否定历史非增量的 18 CA1416 + 1 CS8604（共 19 警告）/0 错误。`payload-build --no-build` 不是新的编译计数；解决方案仅还原 exit 0 不计作全测试通过。
