# ResponsesLab

`ApiRelay` 是基于 .NET 10 和 YARP 的固定上游 HTTP 转发服务。`OpenAI.Responses.Tests` 是预留的 xUnit 实验项目。

## 本地运行

在本目录执行 `dotnet run --project ApiRelay`，或在 Visual Studio 中将 `ApiRelay` 设为启动项目。服务仅监听 IPv4 回环地址 `http://127.0.0.1:5690`，开发配置会启用转发调试日志。

在 `ApiRelay/appsettings.json` 中设置 `Relay:Destination`，也可用环境变量 `Relay__Destination` 覆盖。该值只包含协议、主机和可选端口，默认 `https://api.openai.com`。将客户端的完整请求地址指向 `http://127.0.0.1:5690/v1/responses`，并由客户端提供 `Authorization`。

服务保留 HTTP 方法、原始路径和查询串，按 YARP 的 HTTP 标头规则转发；`Host` 由上游地址决定，连接级标头由各自的连接处理。请求和响应正文（包括 SSE）按流转发，不解析、不整包缓冲。请求消息、URI 和日志仍有分配。上游返回的 HTTP 状态码直接传回；传输失败时，YARP 在响应开始前设置错误状态，开始后中止响应流。

## 从 Windows 发布 Linux x64 Native AOT

在 Windows 上安装 .NET 10 SDK，然后在 `ResponsesLab` 目录执行 `dotnet publish ApiRelay/ApiRelay.csproj -c Release -p:PublishProfile=LinuxX64Aot`。该配置使用 `PublishAotClang` 交叉编译，链接目标为 glibc 2.17。

将 `ApiRelay/bin/Release/net10.0/linux-x64/publish/` 部署到 Linux x64 主机，从发布目录运行 `./ApiRelay`。
