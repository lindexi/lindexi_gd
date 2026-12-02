# IMM 沙箱负载上传超时

## product-ui 后续 IMM 尝试

推送 `product-ui-batch` 时发生 HTTP 100 秒超时，客户端退出码 `-1073740791`。`integration-run` 未启动；`xx` → “小希”、单 HIMC、多 HIMC 均未执行，没有该轮原生模块的实际加载 SHA 或安装/卸载清理证据。负载尚未收缩为真正共享的 runtime，不重复大包上传。原始报告未收录在本仓库。

## run-02 辅助证据读取

首次误推含完整 payload 的目录，同样在 100 秒超时。改用紧凑 reader 和单份 JSON 后成功。辅助读取与身份归档工具未收录在本仓库，不是产品依赖；reader 只处理证据，没有触碰系统安装。这次辅助上传超时并不改变 [run-02 的业务结果](./Run-02-Validation-Evidence.md)。
