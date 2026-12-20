using System.Net;
using System.Net.Sockets;
using ConnectionProxy.Core.Encoding;
using ConnectionProxy.Core.Protocol;
using ConnectionProxy.Core.Relay;

namespace ConnectionProxy.ClientLib;

/// <summary>Creates HTTP clients that connect to the local service through the tunnel server.</summary>
public static class ProxyHttpClient
{
    /// <summary>Creates a reusable HTTP/1.1 client. The caller owns the returned client.</summary>
    public static HttpClient Create(string serverHost, int serverPort = TunnelConnections.DefaultClientPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverHost);
        ArgumentOutOfRangeException.ThrowIfLessThan(serverPort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(serverPort, 65535);
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TunnelConnections.HandshakeTimeout,
            ConnectCallback = (_, token) => ConnectAsync(serverHost, serverPort, token)
        };
        return new HttpClient(new PlainHttpHandler { InnerHandler = handler })
        {
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
    }

    private sealed class PlainHttpHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Prepare(request)
                ? base.SendAsync(request, cancellationToken)
                : Task.FromException<HttpResponseMessage>(UnsupportedProtocol());

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Prepare(request) ? base.Send(request, cancellationToken) : throw UnsupportedProtocol();

        private static bool Prepare(HttpRequestMessage request)
        {
            if (request.RequestUri?.Scheme != Uri.UriSchemeHttp || request.Version != HttpVersion.Version11)
            {
                return false;
            }

            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            return true;
        }

        private static HttpRequestException UnsupportedProtocol() => new("隧道仅支持明文 HTTP/1.1 请求。");
    }

    private static async ValueTask<Stream> ConnectAsync(string serverHost, int serverPort, CancellationToken cancellationToken)
    {
        var client = new TcpClient();
        var transferred = false;
        var operation = "建立 TCP 连接";
        try
        {
            await client.ConnectAsync(serverHost, serverPort, cancellationToken).ConfigureAwait(false);
            TunnelConnections.Configure(client);
            var stream = client.GetStream();
            operation = "等待服务端配对";
            await TunnelProtocol.WriteAsync(stream, new(TunnelMessageType.Connect), cancellationToken, pad: true).ConfigureAwait(false);
            var result = await TunnelProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            if (result.Type != TunnelMessageType.Ready)
            {
                throw new InvalidDataException($"收到 {result.Type}（配对编号 {result.ConnectionId}）。");
            }

            var encoded = new XorStream(stream);
            transferred = true;
            return encoded;
        }
        catch (Exception exception) when (exception is SocketException or IOException or InvalidDataException)
        {
            throw new HttpRequestException($"中间服务器 {serverHost}:{serverPort}：{operation}失败。", exception);
        }
        finally
        {
            if (!transferred)
            {
                client.Dispose();
            }
        }
    }
}
