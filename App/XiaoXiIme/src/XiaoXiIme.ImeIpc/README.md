# XiaoXiIme.ImeIpc

本模块基于 dotnetCampus.Ipc 的 JSON 直接路由，连接 IME 模块、Host 和 UI。
产品内部组件同版本发布，IPC 合同由通信双方同步修改，不做跨版本兼容。

## 通信流程

- IME 模块将按键和输入目标信息发给 Host。Host 按 `ImeSessionId` 隔离会话，返回按键处理结果、会话快照和可选的上屏文本。IME 模块负责写回 Win32 输入上下文。
- UI 通过 `GetUiState` 按焦点窗口和进程查找输入会话。无法确定目标时隐藏候选窗。
- 产品 UI 使用独立端点接收打开窗口、打开设置和退出命令。

## 诊断

- 连接失败或输入延迟：核对两端的服务名，检查[连接、请求和总操作超时及重试次数](Runtime/XiaoXiImeIpcOptions.cs)。同步按键调用会等待 IPC 返回。
- Host 或词典异常：通过 `GetHostStatus` 查看[运行状态、最近错误、词典加载及回退情况](Contracts/HostStatus/ImeHostStatus.cs)。
- 候选显示异常：用同一 `ImeSessionId` 对比 `GetSnapshot` 和 `GetUiState` 的结果。

## 源码入口

- [消息合同](Contracts/) · [路由](Routing/XiaoXiImeIpcRoutes.cs) · [AOT JSON 源生成上下文](Serialization/XiaoXiImeIpcJsonSerializerContext.cs)
- [客户端](Runtime/XiaoXiImeIpcClient.cs) · [服务端](Runtime/XiaoXiImeIpcServer.cs) · [产品 UI 通知](Runtime/ProductUiIpc.cs)
