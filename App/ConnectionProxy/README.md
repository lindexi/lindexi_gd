# ConnectionProxy

隔离网络中的明文 HTTP/1.1 隧道。多个终端通过中间服务器访问同一个本地 HTTP 服务。中间服务器不解析 HTTP；隧道不使用 TLS 或身份校验。固定字符串 XOR 是可逆编码，不提供保密性。

## 运行

1. 启动 `ConnectionProxy.Server`，默认监听终端端口 `5791` 和转发端口 `5766`。可通过 `ConnectionProxy.Server <终端端口> <转发端口>` 同时覆盖两个端口。
2. 为本地服务选择一种接入方式：
   - 独立部署：启动 `ConnectionProxy.Forwarder --ConnectionProxyServerUrl 123.123.123.123:5766 --LocalForwarderUrl 127.0.0.1:6666`，并让本地 HTTP 服务监听 `127.0.0.1:6666`。将示例 IP 替换为实际的中间服务器地址。
   - ASP.NET Core：引用 `ConnectionProxy.AspNetCoreLib`，导入 `ConnectionProxy.AspNetCoreLib.Hosting`，启动前调用 `builder.Services.AddConnectionProxy("<中间服务器地址>", 8080)`，并让 Kestrel 监听 `http://127.0.0.1:8080`。
   - 两种方式均默认连接中间服务器的 `5766`。需要覆盖时，独立程序在 `--ConnectionProxyServerUrl` 的地址后附加端口；ASP.NET Core 在地址和本地端口之间传入转发端口。
3. 终端引用 `ConnectionProxy.ClientLib`，使用 `ProxyHttpClient.Create("<中间服务器地址>")` 创建并长期复用 `HttpClient`。终端默认连接 `5791`，也可显式指定端口。以本地服务所需的 URI 发送 HTTP 请求，例如 `http://device/status`；URI 不用于拨号。若服务返回重定向，由调用方决定是否跟随。

转发端掉线后自动重新建立控制连接；已配对的数据连接不依赖控制连接。业务请求是否重试由调用方决定。

## 发布中间服务器

从仓库根目录运行 `dotnet publish src/ConnectionProxy.Server -c Release -r linux-x64`，生成面向 glibc 的 Native AOT 可执行文件。Windows 发布由 `PublishAotClang` 提供交叉编译工具链；在 Linux 上发布需安装 .NET 8 SDK、Clang 和 zlib 开发包。

产物位于 `src/ConnectionProxy.Server/bin/Release/net8.0/linux-x64/publish/`。部署目录 `deploy/systemd` 提供服务单元，默认从 `/opt/connection-proxy` 启动。

## 抓包还原

每条握手消息以版本（1 字节）和头体长度（2 字节，大端，不含前缀）开头。头体前 9 字节是类型（1 字节）和配对编号（8 字节，大端），剩余字节为填充或扩展。消息类型编号见 `TunnelMessageType`。在终端连接上，从 `Connect` 和 `Ready` 各自的结束位置开始按方向重组业务字节；在转发端数据连接上，发往中间服务器的业务字节紧跟 `Data`，反方向从连接的第一个字节开始。每个方向独立从偏移零循环异或 UTF-8 字符串 `ConnectionProxy`；不按 TCP 包重置偏移。
