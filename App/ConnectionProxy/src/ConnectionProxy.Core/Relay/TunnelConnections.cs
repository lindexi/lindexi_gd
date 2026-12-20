using System.Net.Sockets;

namespace ConnectionProxy.Core.Relay;

/// <summary>Creates sockets with the same settings at both ends of a tunnel.</summary>
public static class TunnelConnections
{
    /// <summary>Default TCP port for terminal connections to the tunnel server.</summary>
    public const int DefaultClientPort = 5791;

    /// <summary>Default TCP port for forwarder connections to the tunnel server.</summary>
    public const int DefaultForwarderPort = 5766;

    /// <summary>Bounds connection establishment without limiting established data connections.</summary>
    public static TimeSpan HandshakeTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>Enables low-latency sends and lets TCP detect a lost idle peer.</summary>
    public static void Configure(TcpClient connection)
    {
        connection.NoDelay = true;
        connection.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        connection.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
        connection.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
    }

}
