using System.Net;
using System.Net.Sockets;
using ConnectionProxy.Core.Protocol;
using ConnectionProxy.Core.Relay;
using Microsoft.Extensions.Logging;

namespace ConnectionProxy.Server.Sessions;

internal sealed partial class TunnelServer(int clientPort, int forwarderPort, ILogger logger)
{
    private readonly object _gate = new();
    private readonly Dictionary<long, PendingConnection> _pending = new();
    private ControlConnection? _control;
    private long _nextConnectionId = Random.Shared.NextInt64(long.MaxValue / 2);

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var clients = new TcpListener(IPAddress.Any, clientPort);
        var forwarders = new TcpListener(IPAddress.Any, forwarderPort);
        try
        {
            Start(clients, clientPort);
            Start(forwarders, forwarderPort);
            await Task.WhenAll(
                AcceptAsync(clients, clientPort, HandleClientAsync, cancellationToken),
                AcceptAsync(forwarders, forwarderPort, HandleForwarderAsync, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            clients.Stop();
            forwarders.Stop();
        }
    }

    private static void Start(TcpListener listener, int port)
    {
        try
        {
            listener.Start();
        }
        catch (SocketException exception)
        {
            throw new IOException($"无法监听 0.0.0.0:{port}。", exception);
        }
    }

    private async Task AcceptAsync(TcpListener listener, int port, Func<TcpClient, CancellationToken, Task> handle,
        CancellationToken cancellationToken)
    {
        var connections = new HashSet<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient connection;
                try
                {
                    connection = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException exception) when (!cancellationToken.IsCancellationRequested)
                {
                    AcceptFailed(logger, port, exception);
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                connections.RemoveWhere(static task => task.IsCompletedSuccessfully);
                connections.Add(handle(connection, cancellationToken));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Active handlers share the listener's shutdown token.
        }
        finally
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            var remote = client.Client.RemoteEndPoint;
            PendingConnection? pending = null;
            var operation = "读取客户端握手";
            try
            {
                TunnelConnections.Configure(client);
                var stream = client.GetStream();
                TcpClient? provider = null;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TunnelConnections.HandshakeTimeout);
                    var request = await TunnelProtocol.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
                    if (request.Type != TunnelMessageType.Connect)
                    {
                        throw new InvalidDataException($"需要 Connect 消息，收到 {request.Type}。");
                    }

                    operation = "通知转发程序并等待配对";
                    pending = RegisterPending();
                    if (pending is not null)
                    {
                        try
                        {
                            await pending.Control.NotifyAsync(pending.Id, timeout.Token).ConfigureAwait(false);
                            provider = await pending.Completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
                            exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                        {
                            ClientFailed(logger, pending.Id, remote, operation, exception);
                        }
                    }

                    operation = "返回配对结果";
                    using var replyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    replyTimeout.CancelAfter(TunnelConnections.HandshakeTimeout);
                    await TunnelProtocol.WriteAsync(stream, new(provider is null ? TunnelMessageType.Failed : TunnelMessageType.Ready,
                        pending?.Id ?? 0), replyTimeout.Token).ConfigureAwait(false);
                    if (provider is null)
                    {
                        return;
                    }
                }

                operation = "双向转发";
                await TcpRelay.RunAsync(client, stream, provider, provider.GetStream(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutdown closes both sides in the connection owner.
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException or OperationCanceledException)
            {
                ClientFailed(logger, pending?.Id ?? 0, remote, operation, exception);
            }
            finally
            {
                if (pending is not null)
                {
                    lock (_gate)
                    {
                        _pending.Remove(pending.Id);
                        pending.Completion.TrySetResult(null);
                    }

                    (await pending.Completion.Task.ConfigureAwait(false))?.Dispose();
                }
            }
        }
    }

    private PendingConnection? RegisterPending()
    {
        lock (_gate)
        {
            if (_control is null)
            {
                return null;
            }

            var pending = new PendingConnection(++_nextConnectionId, _control);
            _pending.Add(pending.Id, pending);
            return pending;
        }
    }

    private async Task HandleForwarderAsync(TcpClient forwarder, CancellationToken cancellationToken)
    {
        var remote = forwarder.Client.RemoteEndPoint;
        var transferred = false;
        var message = default(TunnelMessage);
        try
        {
            TunnelConnections.Configure(forwarder);
            var stream = forwarder.GetStream();
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TunnelConnections.HandshakeTimeout);
                message = await TunnelProtocol.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
            }

            switch (message.Type)
            {
                case TunnelMessageType.Control:
                    await MaintainControlAsync(new ControlConnection(forwarder, stream), cancellationToken).ConfigureAwait(false);
                    break;
                case TunnelMessageType.Data:
                case TunnelMessageType.Failed:
                    lock (_gate)
                    {
                        if (_pending.Remove(message.ConnectionId, out var pending))
                        {
                            var data = message.Type == TunnelMessageType.Data ? forwarder : null;
                            transferred = pending.Completion.TrySetResult(data) && data is not null;
                        }
                    }
                    break;
                default:
                    throw new InvalidDataException($"转发程序端口不处理 {message.Type} 消息。");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The forwarder reconnects when the server is available again.
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException or OperationCanceledException)
        {
            ForwarderFailed(logger, remote, message.Type, message.ConnectionId, exception);
        }
        finally
        {
            if (!transferred)
            {
                forwarder.Dispose();
            }
        }
    }

    private async Task MaintainControlAsync(ControlConnection control, CancellationToken cancellationToken)
    {
        ControlConnection? previous;
        lock (_gate)
        {
            previous = _control;
            _control = control;
        }

        previous?.Close();
        try
        {
            // The control stream is write-only after registration. Read for peer closure.
            var buffer = new byte[1];
            while (await control.Stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) != 0)
            {
            }
        }
        catch (ObjectDisposedException) when (control.IsClosed)
        {
            // A replacement control connection or a failed notice has closed this socket.
        }
        finally
        {
            lock (_gate)
            {
                if (_control == control)
                {
                    _control = null;
                }

                foreach (var pending in _pending.Values)
                {
                    if (pending.Control == control)
                    {
                        pending.Completion.TrySetResult(null);
                    }
                }
            }
        }
    }

    private sealed record PendingConnection(long Id, ControlConnection Control)
    {
        internal TaskCompletionSource<TcpClient?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ControlConnection(TcpClient client, NetworkStream stream)
    {
        private readonly SemaphoreSlim _writes = new(1);
        private int _closed;
        internal NetworkStream Stream => stream;
        internal bool IsClosed => Volatile.Read(ref _closed) != 0;

        internal void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                client.Dispose();
            }
        }

        internal async Task NotifyAsync(long id, CancellationToken cancellationToken)
        {
            await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await TunnelProtocol.WriteAsync(stream, new(TunnelMessageType.Notice, id), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // An interrupted write can leave a partial header on the control connection.
                Close();
                throw;
            }
            finally
            {
                _writes.Release();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Server][Accept] 端口 {Port} 接收连接失败，将继续监听。")]
    private static partial void AcceptFailed(ILogger logger, int port, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Server][Client] 终端 {RemoteEndpoint} 的连接 {ConnectionId} 无法完成：{Operation}。")]
    private static partial void ClientFailed(ILogger logger, long connectionId, EndPoint? remoteEndpoint, string operation, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "[Server][Forwarder] 转发端 {RemoteEndpoint} 的 {MessageType} 会话（连接 {ConnectionId}）中断。")]
    private static partial void ForwarderFailed(ILogger logger, EndPoint? remoteEndpoint, TunnelMessageType messageType, long connectionId, Exception exception);
}
