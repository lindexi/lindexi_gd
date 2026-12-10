using System.Net;
using System.Net.Sockets;
using ConnectionProxy.AspNetCoreLib.Hosting;
using ConnectionProxy.ClientLib;
using ConnectionProxy.Core.Forwarding;
using ConnectionProxy.Server.Sessions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ConnectionProxy.Tests.EndToEnd;

public sealed class HttpTunnelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentClientsReceiveCompleteResponses(bool useAspNetHosting)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var (clientPort, forwarderPort, localPort) = GetPorts();
        var server = new TunnelServer(clientPort, forwarderPort, NullLogger.Instance);
        var serverTask = server.RunAsync(stop.Token);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{localPort}");
        if (useAspNetHosting)
        {
            builder.Services.AddConnectionProxy("127.0.0.1", forwarderPort, localPort);
        }

        await using var app = builder.Build();
        var body = new string('a', 256 * 1024);
        app.MapGet("/ready", () => "ready");
        app.MapGet("/data/{id}", (string id) => id + body);
        var forwarderTask = Task.CompletedTask;
        try
        {
            await app.StartAsync(stop.Token);
            if (!useAspNetHosting)
            {
                forwarderTask = new LoopbackForwarder("127.0.0.1", forwarderPort, localPort, NullLogger.Instance).RunAsync(stop.Token);
            }

            using var first = ProxyHttpClient.Create("127.0.0.1", clientPort);
            using var second = ProxyHttpClient.Create("127.0.0.1", clientPort);
            await WaitUntilReadyAsync(first, stop.Token);

            var results = await Task.WhenAll(
                first.GetStringAsync("http://device/data/first", stop.Token),
                second.GetStringAsync("http://device/data/second", stop.Token));

            Assert.Equal(new[] { "first" + body, "second" + body }, results);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(serverTask, forwarderTask, app.StopAsync());
        }
    }

    [Fact]
    public async Task ForwarderReconnectsAfterServerReturns()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var firstServerStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var (clientPort, forwarderPort, localPort) = GetPorts();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{localPort}");
        await using var app = builder.Build();
        app.MapGet("/ready", () => "ready");
        await app.StartAsync(stop.Token);

        var firstServer = new TunnelServer(clientPort, forwarderPort, NullLogger.Instance).RunAsync(firstServerStop.Token);
        var forwarder = new LoopbackForwarder("127.0.0.1", forwarderPort, localPort, NullLogger.Instance).RunAsync(stop.Token);
        var replacement = Task.CompletedTask;
        try
        {
            using var client = ProxyHttpClient.Create("127.0.0.1", clientPort);
            await WaitUntilReadyAsync(client, stop.Token);
            await firstServerStop.CancelAsync();
            await firstServer;
            replacement = new TunnelServer(clientPort, forwarderPort, NullLogger.Instance).RunAsync(stop.Token);

            await WaitUntilReadyAsync(client, stop.Token);
            var response = await client.GetStringAsync("http://device/ready", stop.Token);

            Assert.Equal("ready", response);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(firstServer, replacement, forwarder, app.StopAsync());
        }
    }

    private static async Task WaitUntilReadyAsync(HttpClient client, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                using var response = await client.GetAsync("http://device/ready", cancellationToken);
                response.EnsureSuccessStatusCode();
                return;
            }
            catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    private static (int Client, int Forwarder, int Local) GetPorts()
    {
        using var client = new TcpListener(IPAddress.Loopback, 0);
        using var forwarder = new TcpListener(IPAddress.Loopback, 0);
        using var local = new TcpListener(IPAddress.Loopback, 0);
        client.Start();
        forwarder.Start();
        local.Start();
        return (((IPEndPoint)client.LocalEndpoint).Port, ((IPEndPoint)forwarder.LocalEndpoint).Port,
            ((IPEndPoint)local.LocalEndpoint).Port);
    }
}
