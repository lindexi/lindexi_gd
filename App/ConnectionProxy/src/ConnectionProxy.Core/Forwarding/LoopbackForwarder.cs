using System.Net;
using System.Net.Sockets;
using ConnectionProxy.Core.Encoding;
using ConnectionProxy.Core.Protocol;
using ConnectionProxy.Core.Relay;
using Microsoft.Extensions.Logging;

namespace ConnectionProxy.Core.Forwarding;

/// <summary>Connects an existing loopback HTTP listener to a tunnel server.</summary>
public sealed partial class LoopbackForwarder(string serverHost, int serverPort, int localPort, ILogger logger)
{
    /// <summary>Maintains the control connection and serves concurrent data connections until canceled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var connections = new HashSet<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var control = new TcpClient();
                    var stream = await OpenControlAsync(control, cancellationToken).ConfigureAwait(false);
                    while (true)
                    {
                        var notice = await TunnelProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                        if (notice.Type != TunnelMessageType.Notice)
                        {
                            throw new InvalidDataException($"Expected Notice, received {notice.Type}.");
                        }

                        connections.RemoveWhere(static task => task.IsCompletedSuccessfully);
                        connections.Add(ForwardAsync(notice.ConnectionId, cancellationToken));
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or InvalidDataException)
                {
                    ControlFailed(logger, serverHost, serverPort, exception);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The data handlers also observe shutdown before the service returns.
        }
        finally
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }
    }

    private async Task<NetworkStream> OpenControlAsync(TcpClient control, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TunnelConnections.HandshakeTimeout);
        await control.ConnectAsync(serverHost, serverPort, timeout.Token).ConfigureAwait(false);
        TunnelConnections.Configure(control);
        var stream = control.GetStream();
        await TunnelProtocol.WriteAsync(stream, new(TunnelMessageType.Control), timeout.Token, pad: true).ConfigureAwait(false);
        return stream;
    }

    private async Task ForwardAsync(long connectionId, CancellationToken cancellationToken)
    {
        using var local = new TcpClient(AddressFamily.InterNetwork);
        using var tunnel = new TcpClient();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TunnelConnections.HandshakeTimeout);
                try
                {
                    await local.ConnectAsync(IPAddress.Loopback, localPort, timeout.Token).ConfigureAwait(false);
                    TunnelConnections.Configure(local);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is SocketException or OperationCanceledException)
                {
                    LocalFailed(logger, connectionId, localPort, exception);
                    await SendFailureAsync(connectionId, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await OpenDataAsync(tunnel, new(TunnelMessageType.Data, connectionId), timeout.Token).ConfigureAwait(false);
            }

            using var decoded = new XorStream(tunnel.GetStream());
            await TcpRelay.RunAsync(tunnel, decoded, local, local.GetStream(), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disposing the sockets ends this connection during shutdown.
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
            DataFailed(logger, connectionId, serverHost, serverPort, localPort, exception);
        }
    }

    private async Task SendFailureAsync(long connectionId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TunnelConnections.HandshakeTimeout);
        using var reply = new TcpClient();
        await OpenDataAsync(reply, new(TunnelMessageType.Failed, connectionId), timeout.Token).ConfigureAwait(false);
    }

    private async Task OpenDataAsync(TcpClient tunnel, TunnelMessage message, CancellationToken cancellationToken)
    {
        await tunnel.ConnectAsync(serverHost, serverPort, cancellationToken).ConfigureAwait(false);
        TunnelConnections.Configure(tunnel);
        await TunnelProtocol.WriteAsync(tunnel.GetStream(), message, cancellationToken, pad: true).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Forwarder][Control] 与 {ServerHost}:{ServerPort} 的控制连接中断，将重新连接。")]
    private static partial void ControlFailed(ILogger logger, string serverHost, int serverPort, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Forwarder][ConnectLocal] 连接 {ConnectionId} 无法拨通 127.0.0.1:{LocalPort}。")]
    private static partial void LocalFailed(ILogger logger, long connectionId, int localPort, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Forwarder][Data] 连接 {ConnectionId} 在 {ServerHost}:{ServerPort} 与 127.0.0.1:{LocalPort} 之间转发失败。")]
    private static partial void DataFailed(ILogger logger, long connectionId, string serverHost, int serverPort, int localPort, Exception exception);
}
