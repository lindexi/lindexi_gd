using System.Net;
using System.Net.Sockets;
using ConnectionProxy.Core.Relay;

namespace ConnectionProxy.Tests.EndToEnd;

public sealed class RelayTests
{
    [Fact]
    public async Task HalfClosePreservesResponseDirection()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        using var service = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, stop.Token);
        using var left = await listener.AcceptTcpClientAsync(stop.Token);
        await service.ConnectAsync(IPAddress.Loopback, port, stop.Token);
        using var right = await listener.AcceptTcpClientAsync(stop.Token);
        var relay = TcpRelay.RunAsync(left, left.GetStream(), right, right.GetStream(), stop.Token);
        var clientStream = client.GetStream();
        var serviceStream = service.GetStream();
        var response = new byte[] { 1, 2, 3 };
        using var received = new MemoryStream();

        try
        {
            client.Client.Shutdown(SocketShutdown.Send);
            await serviceStream.CopyToAsync(Stream.Null, stop.Token);
            await serviceStream.WriteAsync(response, stop.Token);
            service.Client.Shutdown(SocketShutdown.Send);
            await clientStream.CopyToAsync(received, stop.Token);
            await relay.WaitAsync(stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            await relay;
        }

        Assert.Equal(response, received.ToArray());
    }
}
