using ConnectionProxy.Core.Forwarding;
using ConnectionProxy.Core.Relay;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

(string? serverUrl, string? localUrl) = args switch
{
    ["--ConnectionProxyServerUrl", var server, "--LocalForwarderUrl", var local] => (server, local),
    ["--LocalForwarderUrl", var local, "--ConnectionProxyServerUrl", var server] => (server, local),
    _ => (null, null)
};

if (serverUrl is null || localUrl is null)
{
    Console.Error.WriteLine("用法：ConnectionProxy.Forwarder --ConnectionProxyServerUrl <中间服务器地址[:端口]> --LocalForwarderUrl <127.0.0.1:端口>");
    return 2;
}

if (!TryParseEndpoint(serverUrl, out var serverHost, out var serverPort) || serverPort == 0)
{
    Console.Error.WriteLine($"--ConnectionProxyServerUrl 无效：{serverUrl}。请输入主机名或 IP 地址，可附带端口。");
    return 2;
}

if (!TryParseEndpoint(localUrl, out var localHost, out var localPort) || localHost != "127.0.0.1" || localPort < 1)
{
    Console.Error.WriteLine($"--LocalForwarderUrl 无效：{localUrl}。请输入 127.0.0.1:端口。");
    return 2;
}

if (serverPort == -1)
{
    serverPort = TunnelConnections.DefaultForwarderPort;
}

var builder = Host.CreateApplicationBuilder();
builder.Services.AddHostedService(services => new ForwardingService(new LoopbackForwarder(
    serverHost, serverPort, localPort, services.GetRequiredService<ILogger<ForwardingService>>())));
using var host = builder.Build();
await host.RunAsync();
return 0;

static bool TryParseEndpoint(string text, out string host, out int port)
{
    if (text.AsSpan().IndexOfAny("/\\?#@") < 0 &&
        Uri.TryCreate($"tcp://{text}", UriKind.Absolute, out var endpoint) &&
        endpoint.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
    {
        host = endpoint.IdnHost;
        port = endpoint.Port;
        return true;
    }

    host = string.Empty;
    port = -1;
    return false;
}

internal sealed class ForwardingService(LoopbackForwarder forwarder) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => forwarder.RunAsync(stoppingToken);
}
