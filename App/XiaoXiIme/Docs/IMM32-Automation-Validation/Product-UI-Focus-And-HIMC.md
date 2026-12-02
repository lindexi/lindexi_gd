# 关于窗口关闭后，真实 EDIT 未恢复稳定焦点与 HIMC

## v4b 起始记录

v4b 实测报告为 7 PASS / 1 FAIL。real-bar、tested-pid（9460）、about-real-button、normal-ui-exit、entry-lock-reacquisition、reopened-normal-exit、native-target-normal-exit 通过。关闭关于后，`RestoreTargetAsync` 抛出真实 EDIT 未恢复稳定 foreground/focus/HIMC 的错误。49 次焦点快照记录 foreground/window=263684、focus/edit=525786、HIMC=0；测试宿主未创建关联 HIMC。流程提前失败，不能视作状态栏不抢焦点或设置交互通过；该报告未执行 IMM xx/单/多场景。

## 修正测试上下文后的结果

仅修正真实测试上下文的建立和成对清理，不改业务代码、不弱化断言。定向托管测试 ProductSettings/UI 34/34、Integration 113/113、IPC 27/27、Module 148/148，零失败、零跳过；最终增量 Release 0 警告、0 错误，宿主/runner 已发布，之后未改代码。

产品最终报告任务 `4364a7698abc4a4494ee1960a2b6983e` 仍为 7 PASS / 1 FAIL。新焦点数据为 197944/0/0；推送目录遗留 `.stop` 导致目标退出，旧焦点日志前 49 行不属于该轮。因此不能据此验证 HIMC 修复，也不能判定状态栏是否抢焦点。真实关于和正常退出/锁重获通过；产品正常请求退出、无 Kill，未进行全系统残留枚举。原始报告未收录在本仓库。

- UI publish/actual DLL 的 SHA-256 均为 `1F8E0F320ED58603A6D6AE0366C3B7AED9214CCE7A82D54A98DFE65CE03E70CC`。
- UI publish/actual EXE 的 SHA-256 均为 `E90C359F2AA675755D50E94D468E6E18F56FB6609F9AC5002E90930B83A4CB85`。
- source SHA、宿主/runner 的实际身份尚缺。

## 尚未验收

用干净紧凑的负载重跑，先诊断 Windows 前台授权及产品 `noactivate`；保留严格断言，不以增加延迟刷通过。仍需验收设置应用/取消/默认、隐藏恢复、状态栏不抢焦点。状态栏拖拽菜单、活动原生组合保存未覆盖；两方案重启后真实取词本批明确不完成。不扩 DPI、不用假窗口冒充 IME。同期的 [IMM 沙箱上传阻塞](./Sandbox-Payload-Upload-Timeout.md)另记。
